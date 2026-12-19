using System.Data;
using DubUrl.Querying.TypeMapping;

namespace DubUrl.Provider.Quixote.Sql;

public class QuixoteTypeMapper : AnsiTypeMapper
{
    public static new QuixoteTypeMapper Instance { get; } = new();

    protected QuixoteTypeMapper()
    {
        AddOrReplace(DbType.Single, "REAL");
        AddOrReplace(DbType.Binary, "BLOB");
        AddOrReplace(DbType.DateTime2, "TIMESTAMP");
        AddOrReplace(DbType.DateTimeOffset, "TIMESTAMP WITH TIME ZONE");
        AddOrReplace(DbType.Time, "TIME");
    }
}
