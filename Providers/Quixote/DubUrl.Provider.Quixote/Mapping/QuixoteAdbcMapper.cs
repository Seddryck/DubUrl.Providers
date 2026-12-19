using System.Data.Common;
using DubUrl.Mapping;
using DubUrl.Discovery;
using DubUrl.Provider.Quixote.Connectivity;
using DubUrl.Provider.Quixote.Discovery;
using DubUrl.Provider.Quixote.Rewriting;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;

namespace DubUrl.Provider.Quixote.Mapping;

[WrapperMapper<AdbcConnectivity, PositionalParametrizer>("DubUrl.Provider.Quixote.Adbc")]
[SchemaDiscovery(typeof(QuixoteMetadataReader))]
public class QuixoteAdbcMapper : BaseMapper
{
    public QuixoteAdbcMapper(DbConnectionStringBuilder csb, IDialect dialect, IParametrizer parametrizer)
        : base(new QuixoteRewriter(csb), dialect, parametrizer) { }
}
