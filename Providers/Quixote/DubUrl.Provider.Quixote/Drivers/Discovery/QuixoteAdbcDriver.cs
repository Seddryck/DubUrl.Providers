using DubUrl.Locating.AdbcDriver;
using DubUrl.Provider.Quixote.Mapping;
using DubUrl.Provider.Quixote.Metadata;

namespace DubUrl.Provider.Quixote.Drivers.Discovery;

[AdbcDriver<QuixoteAdbcMapper, QuixoteDatabase>]
public class QuixoteAdbcDriver { }
