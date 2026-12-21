namespace Strom;

/// <summary>
/// The store refuses a commit, and every later one, because the file holds a commit that the server does not have: the disk
/// stored it but reported a failure (P3). Only a restart, which reads that commit, lets the server store commits again.
/// </summary>
public sealed class RestartNeededException()
    : Exception("The file holds a commit that the disk stored but reported as failed. The server has to be restarted before it can store another.");
