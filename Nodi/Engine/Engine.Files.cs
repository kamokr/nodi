namespace Nodi;

public sealed partial class Engine
{
    private readonly UnusedFiles _unused;

    private IFileStore FileStore => _store as IFileStore ?? throw new Refused(Refusals.NoFiles());

    // ---- uploading (Files' B3 and B4) ----

    /// <summary>Uploads a file for an account. The upload is refused before any of the bytes are read, unless the account may use such a file in the place now.</summary>
    /// <param name="name">One that <see cref="FileRef.IsName"/> allows.</param>
    /// <param name="mediaType">One that <see cref="FileRef.IsMediaType"/> allows.</param>
    /// <param name="size">The number of bytes that <paramref name="content"/> has.</param>
    /// <returns>What names the file. The account can use it in this place, until it is deleted because nothing has used it.</returns>
    /// <exception cref="Refused">Nothing was read.</exception>
    /// <exception cref="InvalidDataException">The content has another size. Nothing remains of the file.</exception>
    public async Task<FileRef> UploadAsync(Uuid account, FilePlace place, string name, string mediaType, long size, Stream content, CancellationToken cancelled = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        var (store, file) = (FileStore, NewFile(name, mediaType, size));
        var property = PropertyAt(account, place);
        var one = new Values().With(property, property.HasElements ? "file" : default(Key), property.Hold(file));   // the settings judge the value, whatever its key
        if (property.Limits.Where(l => l.Broken(one) > 0).Select(l => Refusals.Broken(null, property, l)).ToList() is { Count: > 0 } wrong)
            throw new Refused(wrong);
        return await CreateAsync(store, file, account, place, content, cancelled).ConfigureAwait(false);
    }

    /// <summary>A file that server code creates in a scope, for which there are no limits.</summary>
    internal Task<FileRef> CreateFileAsync(string name, string mediaType, Stream content, CancellationToken cancelled)
        => CreateAsync(FileStore, NewFile(name, mediaType, 0), null, null, content, cancelled);

    private static FileRef NewFile(string name, string mediaType, long size)
        => !FileRef.IsName(name) ? throw new ArgumentException("A file cannot have this name.", nameof(name))
            : !FileRef.IsMediaType(mediaType) ? throw new ArgumentException("This is not a media type in lower case and without parameters.", nameof(mediaType))
            : new FileRef(Uuid.NewRandom(), name, mediaType, size);

    private async Task<FileRef> CreateAsync(IFileStore store, FileRef file, Uuid? account, FilePlace? place, Stream content, CancellationToken cancelled)
    {
        _unused.Begin(file.Id, file.Size, account, place);
        try
        {
            var size = await store.CreateAsync(file.Id, content, cancelled).ConfigureAwait(false);
            if (account is not null && size != file.Size)
            {
                store.Delete(file.Id);
                throw new InvalidDataException($"The file has {size} bytes, and not {file.Size}.");
            }
            file = file with { Size = size };
            _unused.Complete(file);
            return file;
        }
        catch
        {
            _unused.Remove(file.Id);
            throw;
        }
    }

    /// <summary>What a place names, if the account may use a file there now: judged like the write, the creation or the invocation that would use it, but without what depends on the other values.</summary>
    private Valued<FileRef> PropertyAt(Uuid account, FilePlace place)
    {
        if (place.TypeOrAction is { } name && Schema.FindAction(name) is not null)
        {
            var (_, action) = Called(account, place.Node, ActionNamed(account, place.Node, name));
            return Holding(action.Arguments.FirstOrDefault(p => p.Name == place.Property), name);
        }

        var scope = Begin(account);
        var (created, id) = ((Members?)null, place.Node);
        if (place.TypeOrAction is { } type)
        {
            (created, id) = (Schema.FindMembers(type) ?? throw new Refused(Refusals.NoType(type)), Uuid.NewRandom());
            scope.Write([new(Cell.Fact(id, EveryNode.Type), new Held(created.TypeJson)), new(Cell.Fact(id, EveryNode.Parent), new Held(place.Node))]);
        }
        var members = created ?? scope.Get(id).Members;
        var property = Holding(members.Find(place.Property), members.Type.Name);
        scope.Write([new(Cell.Fact(id, property.Name), Held.Nothing)]);

        var transition = new Transition(Schema, scope.Base, scope.Writes.Select(w => new Write(w.Key, w.Value)));
        if (Authorize(scope, transition, scope.AccessThen) is { Count: > 0 } problems)
            throw new Refused(problems);
        return created is not null && scope.Get(place.Node).Type is var parent && !created.MayBeUnder(parent) ? throw new Refused(Refusals.WrongParent(place.Node, created.Type, parent)) : property;

        Valued<FileRef> Holding(Property? declared, string of)
            => declared as Valued<FileRef> ?? throw new Refused(declared is null ? Refusals.NoProperty(null, of, place.Property) : Refusals.WrongPlace(declared));
    }

    // ---- who may write what names a file (Files' B5) ----

    /// <summary>Whether a commit may write what names a file to a cell: the cell holds it already, or the file is there for the scope.</summary>
    /// <param name="before">What the scope reads before the commit. What the commit itself writes says nothing about whether the file is there.</param>
    private bool MayName(Scope scope, Cell cell, Held held, FilePlace place, Reader before)
    {
        var file = held.File!;
        return Held.AreSame(before.World[cell], held) || IsThere(file, scope.Account, place, before)
            || (scope.Files.Contains(file) && (_unused.Contains(file) || before.World.Names(file)))   // one that a handler received can have been deleted since
            || (scope.Given.Contains(cell) && scope.Writes.Any(w => !scope.Given.Contains(w.Key) && w.Value?.File == file));   // an initial value that is computed from a write, which is judged itself
    }

    /// <summary>Whether an account uploaded the file for this place, or reads a cell that names it, and it is exactly this one.</summary>
    private bool IsThere(FileRef file, Uuid? account, FilePlace place, Reader view)
        => _unused.IsFor(file, account, place) || view.World.Naming(file.Id).Any(c => FileIn(view, c) == file);

    private static FileRef? FileIn(Reader view, Cell cell)
        => view.Find(cell.Node) is { } node && node.Members.Find(cell.Property) is { } property ? view.HeldIn(node, property, cell.Key)?.File : null;

    private static IEnumerable<FileRef> FilesIn(IEnumerable<Held?> held) => held.Select(h => h?.File).OfType<FileRef>();

    // ---- downloading (Files' B6) ----

    /// <summary>What names a file, if the account reads it in a cell of this property on this node.</summary>
    /// <param name="file">The id of the file.</param>
    /// <exception cref="Refused"><see cref="Why.NotFound"/>: it does not. Whether there is such a node, property or file makes no difference.</exception>
    public FileRef FindFile(Uuid account, Uuid node, string property, Uuid file)
    {
        var view = Read(account);
        return view.World.Naming(file).Where(c => c.Node == node && c.Property == property).Select(c => FileIn(view, c)).FirstOrDefault(f => f is not null) ?? throw new Refused(Refusals.NoFile(file));
    }

    /// <summary>The bytes of a file, for an account that reads what names it in a cell of this property on this node.</summary>
    /// <inheritdoc cref="FindFile"/>
    public Stream OpenFile(Uuid account, Uuid node, Valued<FileRef> property, Uuid file) => OpenFile(FindFile(account, node, property.Name, file).Id);

    /// <summary>The bytes of a file, for the server, as a stream that can seek.</summary>
    /// <param name="file">The id of the file.</param>
    /// <exception cref="Refused"><see cref="Why.NotFound"/>: there is no such file.</exception>
    public Stream OpenFile(Uuid file) => (_store as IFileStore)?.Open(file) ?? throw new Refused(Refusals.NoFile(file));
}
