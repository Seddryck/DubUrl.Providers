using System.Data.Common;
using DubUrl.Adbc;
using DubUrl.BulkCopy;
using DubUrl.Discovery;
using DubUrl.Mapping;
using DubUrl.Provider.Quixote.Connectivity;
using DubUrl.Provider.Quixote.Discovery;
using DubUrl.Provider.Quixote.Mapping;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;

namespace DubUrl.Provider.Quixote.Adbc.Mapping;

[WrapperMapper<AdbcConnectivity, PositionalParametrizer>("DubUrl.Provider.Quixote.Adbc")]
[SchemaDiscovery(typeof(QuixoteMetadataReader))]
[ArrowBulkCopy(typeof(QuixoteArrowBulkCopyProvider))]
[OpenBulkCopyProvider<AdbcSession, QuixoteOpenBulkCopyProvider>]
[QuixoteSessionBulkCopy]
public sealed class QuixoteIngestionMapper(DbConnectionStringBuilder builder, IDialect dialect, IParametrizer parametrizer)
    : QuixoteAdbcMapper(builder, dialect, parametrizer);
