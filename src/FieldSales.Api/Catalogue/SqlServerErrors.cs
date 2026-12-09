using Microsoft.Data.SqlClient;

namespace FieldSales.Api.Catalogue;

public static class SqlServerErrors
{
    /// <summary>A duplicate key (2627) or a duplicate row in a unique index (2601), raised directly or wrapped.</summary>
    public static bool IsUniqueViolation(Exception exception) => HasSqlError(exception, 2601, 2627);

    /// <summary>A reference another change removed or still needs (547), or this transaction chosen as a deadlock victim (1205),
    /// raised directly or wrapped.</summary>
    public static bool IsReferenceOrDeadlockConflict(Exception exception) => HasSqlError(exception, 547, 1205);

    private static bool HasSqlError(Exception exception, int firstNumber, int secondNumber)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is SqlException sql && (sql.Number == firstNumber || sql.Number == secondNumber)) return true;
        return false;
    }
}
