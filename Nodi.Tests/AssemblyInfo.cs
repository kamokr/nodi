// Descriptors are immutable statics and every test starts its own server.
[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]
