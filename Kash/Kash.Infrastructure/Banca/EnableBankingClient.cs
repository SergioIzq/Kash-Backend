using System.Buffers.Text;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kash.Application.Interfaces;

namespace Kash.Infrastructure.Banca;

/// <summary>
/// Cliente HTTP de https://api.enablebanking.com (sandbox y producción usan el mismo host; lo decide la aplicación).
/// Solo lectura: /application, /aspsps, /auth, /sessions y /accounts/{uid}/balances|transactions.
/// </summary>
public sealed class EnableBankingClient(HttpClient http) : IEnableBankingClient
{
    public const string BaseUrl = "https://api.enablebanking.com/";

    // Saldos preferidos: contabilizado al cierre y disponible del día.
    private static readonly HashSet<string> SaldosPreferidos = ["closingBooked", "interimAvailable"];

    public async Task<string> GetNombreAplicacionAsync(EnableBankingCredenciales credenciales, CancellationToken cancellationToken = default)
    {
        var json = await EnviarAsync(HttpMethod.Get, "application", null, credenciales, cancellationToken);
        return json?["name"]?.GetValue<string>() ?? "";
    }

    public async Task<IReadOnlyList<AspspInfo>> GetBancosAsync(EnableBankingCredenciales credenciales, string pais, CancellationToken cancellationToken = default)
    {
        var json = await EnviarAsync(HttpMethod.Get, $"aspsps?country={Uri.EscapeDataString(pais)}", null, credenciales, cancellationToken);
        return (json?["aspsps"]?.AsArray() ?? [])
            .Where(a => a is not null)
            .Select(a => new AspspInfo(
                a!["name"]!.GetValue<string>(),
                a["country"]!.GetValue<string>(),
                a["logo"]?.GetValue<string>(),
                a["maximum_consent_validity"]?.GetValue<long>()))
            .ToList();
    }

    public async Task<string> IniciarAutorizacionAsync(
        EnableBankingCredenciales credenciales, string banco, string pais, DateTimeOffset validaHasta,
        string urlRetorno, string state, CancellationToken cancellationToken = default)
    {
        var cuerpo = new JsonObject
        {
            ["access"] = new JsonObject { ["valid_until"] = validaHasta.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture) },
            ["aspsp"] = new JsonObject { ["name"] = banco, ["country"] = pais },
            ["state"] = state,
            ["redirect_url"] = urlRetorno,
            ["psu_type"] = "personal"
        };
        var json = await EnviarAsync(HttpMethod.Post, "auth", cuerpo, credenciales, cancellationToken);
        return json?["url"]?.GetValue<string>() ?? throw new EnableBankingException(200, null, "Enable Banking no devolvió la URL de autorización.");
    }

    public async Task<SesionBanco> CrearSesionAsync(EnableBankingCredenciales credenciales, string code, CancellationToken cancellationToken = default)
    {
        var json = await EnviarAsync(HttpMethod.Post, "sessions", new JsonObject { ["code"] = code }, credenciales, cancellationToken)
            ?? throw new EnableBankingException(200, null, "Respuesta vacía de Enable Banking.");

        var cuentas = (json["accounts"]?.AsArray() ?? [])
            .Where(a => a is not null)
            .Select(a => new CuentaSesion(
                a!["uid"]!.GetValue<string>(),
                a["name"]?.GetValue<string>() ?? a["product"]?.GetValue<string>(),
                a["account_id"]?["iban"]?.GetValue<string>(),
                a["currency"]?.GetValue<string>()))
            .ToList();

        return new SesionBanco(
            json["session_id"]!.GetValue<string>(),
            DateTimeOffset.Parse(json["access"]!["valid_until"]!.GetValue<string>(), CultureInfo.InvariantCulture),
            json["aspsp"]?["name"]?.GetValue<string>() ?? "",
            json["aspsp"]?["country"]?.GetValue<string>() ?? "",
            cuentas);
    }

    public async Task CerrarSesionAsync(EnableBankingCredenciales credenciales, string sessionId, CancellationToken cancellationToken = default)
        => await EnviarAsync(HttpMethod.Delete, $"sessions/{Uri.EscapeDataString(sessionId)}", null, credenciales, cancellationToken);

    public async Task<SaldoBanco?> GetSaldoAsync(EnableBankingCredenciales credenciales, string cuentaUid, CancellationToken cancellationToken = default)
    {
        var json = await EnviarAsync(HttpMethod.Get, $"accounts/{Uri.EscapeDataString(cuentaUid)}/balances", null, credenciales, cancellationToken);
        var saldos = (json?["balances"]?.AsArray() ?? [])
            .Where(b => b?["balance_amount"]?["amount"] is not null)
            .Select(b => (
                Tipo: b!["balance_type"]?.GetValue<string>() ?? "",
                Importe: decimal.Parse(b["balance_amount"]!["amount"]!.GetValue<string>(), CultureInfo.InvariantCulture),
                Fecha: Fecha(b["last_change_date_time"]) ?? Fecha(b["reference_date"])))
            .ToList();

        // El más reciente de los preferidos; si el banco no da ninguno de esos, el más reciente de los que haya.
        var candidatos = saldos.Any(s => SaldosPreferidos.Contains(s.Tipo)) ? saldos.Where(s => SaldosPreferidos.Contains(s.Tipo)) : saldos;
        var saldo = candidatos.OrderByDescending(s => s.Fecha ?? DateTimeOffset.MinValue).FirstOrDefault();
        return saldo == default ? null : new SaldoBanco(saldo.Importe, saldo.Fecha);
    }

    public async Task<IReadOnlyList<TransaccionBanco>> GetMovimientosAsync(
        EnableBankingCredenciales credenciales, string cuentaUid, DateOnly desde, CancellationToken cancellationToken = default)
    {
        var movimientos = new List<TransaccionBanco>();
        string? continuacion = null;
        do
        {
            var url = $"accounts/{Uri.EscapeDataString(cuentaUid)}/transactions?date_from={desde:yyyy-MM-dd}"
                + (continuacion is null ? "" : $"&continuation_key={Uri.EscapeDataString(continuacion)}");
            var json = await EnviarAsync(HttpMethod.Get, url, null, credenciales, cancellationToken);

            foreach (var t in json?["transactions"]?.AsArray() ?? [])
            {
                if (t is null) continue;
                // Contabilizados y pendientes de contabilizar (estos entran como provisionales y se sustituyen después).
                var estado = t["status"]?.GetValue<string>() ?? "BOOK";
                if (estado is not ("BOOK" or "PDNG") || Mapear(t, cuentaUid) is not { } movimiento) continue;
                if (estado == "PDNG")
                {
                    // Clave distinta: el mismo id puede volver ya contabilizado y debe entrar como otro movimiento.
                    var clave = "p:" + movimiento.Clave;
                    movimiento = movimiento with { Clave = clave.Length > 200 ? clave[..200] : clave, Provisional = true };
                }
                movimientos.Add(movimiento);
            }

            continuacion = json?["continuation_key"]?.GetValue<string>();
        } while (!string.IsNullOrEmpty(continuacion));

        return movimientos;
    }

    internal static TransaccionBanco? Mapear(JsonNode t, string cuentaUid)
    {
        var importeTexto = t["transaction_amount"]?["amount"]?.GetValue<string>();
        var fechaTexto = (t["booking_date"] ?? t["value_date"] ?? t["transaction_date"])?.GetValue<string>();
        if (importeTexto is null || fechaTexto is null) return null;

        var esGasto = t["credit_debit_indicator"]?.GetValue<string>() == "DBIT";
        var importe = Math.Abs(decimal.Parse(importeTexto, CultureInfo.InvariantCulture)) * (esGasto ? -1 : 1);
        var fecha = DateTime.ParseExact(fechaTexto, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        // Contraparte + concepto: "MERCADONA · COMPRA TARJ. 1234". Va a la descripción del movimiento,
        // que es lo que lee el clasificador del importador.
        var contraparte = (esGasto ? t["creditor"] : t["debtor"])?["name"]?.GetValue<string>();
        var concepto = (t["remittance_information"]?.AsArray() ?? []).Select(r => r?.GetValue<string>()).Where(r => !string.IsNullOrWhiteSpace(r));
        var descripcion = string.Join(" · ", new[] { contraparte }.Concat(concepto)
            .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
        if (descripcion.Length == 0) descripcion = t["bank_transaction_code"]?["description"]?.GetValue<string>() ?? "Movimiento bancario";
        if (descripcion.Length > 500) descripcion = descripcion[..500];

        var clave = t["transaction_id"]?.GetValue<string>() ?? t["entry_reference"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(clave))
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{fechaTexto}|{importe.ToString(CultureInfo.InvariantCulture)}|{descripcion}|{cuentaUid}"));
            clave = "h:" + Convert.ToHexString(hash)[..40];
        }

        var mcc = t["merchant_category_code"]?.GetValue<string>();
        return new TransaccionBanco(clave.Length > 200 ? clave[..200] : clave, fecha, importe, descripcion,
            Mcc: mcc is { Length: 4 } && mcc.All(char.IsDigit) ? mcc : null);
    }

    private async Task<JsonNode?> EnviarAsync(HttpMethod metodo, string ruta, JsonObject? cuerpo, EnableBankingCredenciales credenciales, CancellationToken cancellationToken)
    {
        using var peticion = new HttpRequestMessage(metodo, ruta);
        peticion.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CrearJwt(credenciales));
        if (cuerpo is not null)
            peticion.Content = new StringContent(cuerpo.ToJsonString(), Encoding.UTF8, "application/json");

        using var respuesta = await http.SendAsync(peticion, cancellationToken);
        var texto = await respuesta.Content.ReadAsStringAsync(cancellationToken);
        JsonNode? json = null;
        try { json = string.IsNullOrWhiteSpace(texto) ? null : JsonNode.Parse(texto); } catch (JsonException) { }

        if (!respuesta.IsSuccessStatusCode)
        {
            var mensaje = json?["message"]?.GetValue<string>() ?? respuesta.ReasonPhrase ?? "Error de Enable Banking";
            throw new EnableBankingException((int)respuesta.StatusCode, json?["error"]?.GetValue<string>(), mensaje.Length > 300 ? mensaje[..300] : mensaje);
        }

        return json;
    }

    /// <summary>JWT RS256 con kid = Application ID, válido 1 hora (el máximo que admite Enable Banking es 24 h).</summary>
    internal static string CrearJwt(EnableBankingCredenciales credenciales)
    {
        var ahora = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var cabecera = new JsonObject { ["typ"] = "JWT", ["alg"] = "RS256", ["kid"] = credenciales.ApplicationId };
        var datos = new JsonObject { ["iss"] = "enablebanking.com", ["aud"] = "api.enablebanking.com", ["iat"] = ahora, ["exp"] = ahora + 3600 };

        var firmado = $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(cabecera.ToJsonString()))}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(datos.ToJsonString()))}";
        using var rsa = RSA.Create();
        rsa.ImportFromPem(credenciales.ClavePrivadaPem);
        var firma = rsa.SignData(Encoding.ASCII.GetBytes(firmado), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{firmado}.{Base64Url.EncodeToString(firma)}";
    }

    private static DateTimeOffset? Fecha(JsonNode? nodo)
        => nodo?.GetValue<string>() is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}
