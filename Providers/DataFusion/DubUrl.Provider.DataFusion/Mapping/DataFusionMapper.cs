using System.Data.Common;
using DubUrl.Mapping;
using DubUrl.Provider.DataFusion.Metadata;
using DubUrl.Provider.DataFusion.Rewriting;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;

namespace DubUrl.Provider.DataFusion.Mapping;

[Mapper<DataFusionDatabase, NamedParametrizer>(DataFusionProviderFactory.InvariantName)]
public sealed class DataFusionMapper(DbConnectionStringBuilder builder, IDialect dialect, IParametrizer parametrizer)
    : BaseMapper(new DataFusionRewriter(builder), dialect, parametrizer);
