using DubUrl.Querying;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Dialects.Casters;
using DubUrl.Querying.Dialects.Functions;
using DubUrl.Querying.Dialects.Renderers;
using DubUrl.Querying.TypeMapping;

namespace DubUrl.Provider.FlightSql.Sql;

// Flight SQL is a transport protocol; use portable SQL syntax for generic endpoints.
[DbTypeMapper<AnsiTypeMapper>]
[SqlFunctionMapper<AnsiFunctionMapper>]
[Renderer<AnsiRenderer>]
[ReturnCaster<DateTimeCaster<DateOnly>>]
[ReturnCaster<Converter<decimal>>]
[ReturnCaster<FlightSqlTimestampCaster>]
[ParentLanguage<SqlLanguage>]
public sealed class FlightSqlDialect : BaseDialect
{
    internal FlightSqlDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters,
        IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}

public sealed class FlightSqlTimestampCaster : ICaster<DateTime, DateTimeOffset>
{
    public bool CanCast(Type from, Type to) => from == typeof(DateTimeOffset) && to == typeof(DateTime);
    public DateTime Cast(DateTimeOffset value) => value.UtcDateTime;
    object ICaster.Cast(object value) => Cast((DateTimeOffset)value);
}
