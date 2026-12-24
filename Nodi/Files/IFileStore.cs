namespace Nodi;

/// <summary>
/// A store that also holds the bytes of files (Files). The store itself deletes the files that no stored fact names any more, and at
/// the next start those that none has ever named (B8): <see cref="StoredCommit.Files"/> says which facts name files.
/// </summary>
public interface IFileStore
{
    /// <summary>Writes a file, and returns when its bytes are on disk (Files' B7). If it throws, nothing remains of the file.</summary>
    /// <param name="content">Read to its end.</param>
    /// <returns>The number of bytes.</returns>
    Task<long> CreateAsync(Uuid file, Stream content, CancellationToken cancelled);

    /// <summary>The bytes of a file, as a stream that can seek. A file that is deleted in the meantime can still be read to its end.</summary>
    /// <returns>Null: the store does not hold it.</returns>
    Stream? Open(Uuid file);

    /// <summary>Deletes a file that no fact has named. It does not throw: what cannot be deleted now is deleted later, at the latest at the next start.</summary>
    void Delete(Uuid file);
}
