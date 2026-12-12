using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

using Xunit;

namespace Shirabe.Tests;

public class GeneralSettingsViewModelTests
{
    private static Play AnyPlay() => new(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch,
        TimeSpan.Zero, TimeSpan.Zero, "Song", null, null, null);

    [Fact]
    public async Task History_is_cleared_only_after_the_question_is_confirmed()
    {
        var history = new PlayRecorderTests.History();
        history.Plays.Add(AnyPlay());
        var page = new GeneralSettingsViewModel(new AppSettings()) { History = history };

        page.AskClearCommand.Execute(null);
        page.CancelClearCommand.Execute(null);
        Assert.False(page.IsConfirmingClear);
        Assert.Single(history.Plays);

        page.AskClearCommand.Execute(null);
        Assert.True(page.IsConfirmingClear);
        await page.ConfirmClearCommand.ExecuteAsync(null);

        Assert.Empty(history.Plays);
        Assert.False(page.IsConfirmingClear);
        Assert.Equal("Listening history cleared.", page.ClearResult);
    }

    [Fact]
    public async Task Folders_are_listed_removed_and_sent_to_be_scanned_again()
    {
        var scanner = new FakeScanner { Folders = { "music", "more" } };
        var page = new GeneralSettingsViewModel(new AppSettings()) { Scanner = scanner };
        var asked = new List<string>();
        page.RescanRequested += (_, folder) => asked.Add(folder);

        await page.LoadFoldersAsync();
        page.RescanCommand.Execute("music");
        await page.RemoveFolderCommand.ExecuteAsync("more");

        Assert.Equal(["music"], asked);
        Assert.Equal(["music"], page.Folders);
        Assert.False(page.HasNoFolders);
    }

    [Fact]
    public async Task A_clearing_that_fails_says_so()
    {
        var history = new PlayRecorderTests.History { ClearFailure = new IOException("disk gone") };
        var page = new GeneralSettingsViewModel(new AppSettings()) { History = history };

        await page.ConfirmClearCommand.ExecuteAsync(null);

        Assert.Equal("Not all of the history could be erased: disk gone", page.ClearResult);
    }
}