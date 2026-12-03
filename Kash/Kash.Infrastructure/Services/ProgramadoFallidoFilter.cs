using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;
using Kash.Application.Interfaces;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Filtro global de Hangfire: cuando un job que viene de un job recurrente acaba en Failed (AutomaticRetry ya agotó los
/// reintentos; mientras queden, lo pasa a Scheduled y aquí no se llega), encola el aviso al dueño del programado.
/// Si el job recurrente no es de un programado (banca, papelera...), el aviso no encuentra nada y no hace nada.
/// </summary>
public sealed class ProgramadoFallidoFilter : IApplyStateFilter
{
    public void OnStateApplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
        if (context.NewState is not FailedState) return;
        var crudo = context.Connection.GetJobParameter(context.BackgroundJob.Id, "RecurringJobId");
        if (string.IsNullOrEmpty(crudo)) return;
        var recurringJobId = SerializationHelper.Deserialize<string>(crudo);

        new BackgroundJobClient(context.Storage).Enqueue<IAvisosPushService>(s => s.AvisarProgramadoFallidoAsync(recurringJobId, CancellationToken.None));
    }

    public void OnStateUnapplied(ApplyStateContext context, IWriteOnlyTransaction transaction) { }
}
