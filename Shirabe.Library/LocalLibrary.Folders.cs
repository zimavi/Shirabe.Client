using Microsoft.EntityFrameworkCore;

using Shirabe.Library.Model;

namespace Shirabe.Library;

public sealed partial class LocalLibrary
{
    public async Task<IReadOnlyList<string>> GetFoldersAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var folders = await db.MusicFolders.Select(f => f.Path).ToListAsync(cancellationToken);
        return [.. folders.Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task ForgetFolderAsync(string folder, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        await db.MusicFolders.Where(f => f.Path == folder).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task RememberFolderAsync(string folder, CancellationToken cancellationToken)
    {
        await using var db = new LibraryDbContext(_options);
        if (await db.MusicFolders.AnyAsync(f => f.Path == folder, cancellationToken)) return;

        db.MusicFolders.Add(new MusicFolder { Path = folder });
        await db.SaveChangesAsync(cancellationToken);
    }
}