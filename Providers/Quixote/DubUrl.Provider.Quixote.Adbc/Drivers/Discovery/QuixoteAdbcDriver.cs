using DubUrl.Locating.AdbcDriver;
using DubUrl.Provider.Quixote.Adbc.Mapping;
using DubUrl.Provider.Quixote.Metadata;

namespace DubUrl.Provider.Quixote.Adbc.Drivers.Discovery;

[AdbcDriver<QuixoteIngestionMapper, QuixoteDatabase>]
public class QuixoteAdbcDriver { }
