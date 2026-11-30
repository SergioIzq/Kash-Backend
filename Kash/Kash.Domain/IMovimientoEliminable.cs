namespace Kash.Domain;

/// <summary>
/// Movimiento con borrado lógico (Gasto, Ingreso, Traspaso). <see cref="DeletedAt"/> lo rellena
/// KashDbContext al guardar un Remove; <see cref="Restaurar"/> lo deshace y vuelve a aplicar el saldo.
/// </summary>
public interface IMovimientoEliminable
{
    DateTime? DeletedAt { get; }

    void Restaurar();
}
