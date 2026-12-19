using DubUrl.Mapping;
using DubUrl.Provider.Quixote.Sql;

namespace DubUrl.Provider.Quixote.Metadata;

[Database<QuixoteDialect>("Quixote", ["quixote"], DatabaseCategory.InMemory)]
public class QuixoteDatabase : IDatabase { }
