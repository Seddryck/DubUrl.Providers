using DubUrl.Mapping;
using DubUrl.Provider.DataFusion.Sql;

namespace DubUrl.Provider.DataFusion.Metadata;

[Database<DataFusionDialect>("Apache DataFusion", ["datafusion"], DatabaseCategory.InMemory)]
public sealed class DataFusionDatabase : IDatabase { }
