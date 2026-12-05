using Shirabe.Client.ViewModels;
using Shirabe.PluginHost;
using Shirabe.Plugins;
using Shirabe.Plugins.Packaging;

using Xunit;

namespace Shirabe.Tests;

public sealed class PluginsSettingsViewModelTests : PluginHostTestBase
{
    private readonly FakeFilePicker _files = new();
    private readonly FakeFolderPicker _folders = new();

    private PluginManager _manager = null!;

    private PluginsSettingsViewModel Page()
    {
        _manager = NewManager();
        return new PluginsSettingsViewModel(_manager, services: null, _files, _folders);
    }

    private async Task<(PluginsSettingsViewModel Page, PluginCardViewModel Card)> Installed()
    {
        var page = Page();
        _files.OpenResult = Pack();
        await page.InstallCommand.ExecuteAsync(null);
        await page.Preview!.ConfirmCommand.ExecuteAsync(null);
        return (page, Assert.Single(page.Cards));
    }

    [Fact]
    public void Without_a_manager_the_page_says_plugins_are_not_available()
    {
        var page = new PluginsSettingsViewModel();

        Assert.False(page.IsAvailable);
        Assert.Empty(page.Cards);
    }

    [Fact]
    public async Task Install_asks_first_and_adds_a_switched_off_card_on_confirm()
    {
        var page = Page();
        _files.OpenResult = Pack();

        await page.InstallCommand.ExecuteAsync(null);

        Assert.NotNull(page.Preview);
        Assert.Empty(page.Cards); // nothing is installed before the user confirms

        await page.Preview.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(page.Preview);
        var card = Assert.Single(page.Cards);
        Assert.Equal(Id, card.Id);
        Assert.False(card.IsEnabled);
        Assert.False(page.NoticeIsError);
    }

    [Fact]
    public async Task A_plugin_asking_for_full_access_is_announced_and_allowed_only_after_the_warning()
    {
        var page = Page();
        _files.OpenResult = PackInProcess();
        await page.InstallCommand.ExecuteAsync(null);
        Assert.True(page.Preview!.AsksFullAccess);
        await page.Preview.ConfirmCommand.ExecuteAsync(null);
        var card = Assert.Single(page.Cards);
        Assert.False(card.CanAllowFullAccess); // it is off: nothing to start yet

        card.ToggleCommand.Execute(null);
        await page.Prompt!.ConfirmCommand.ExecuteAsync(null);
        Assert.True(card.CanAllowFullAccess);
        card.AskFullAccessCommand.Execute(null);
        card.CancelFullAccessCommand.Execute(null);
        Assert.False(_manager.Find(Id)!.AllowsFullAccess);

        card.AskFullAccessCommand.Execute(null);
        await card.ConfirmFullAccessCommand.ExecuteAsync(null);
        Assert.Equal((false, true, true), (card.CanAllowFullAccess, card.CanWithdrawFullAccess, card.IsNotIsolated));

        await card.WithdrawFullAccessCommand.ExecuteAsync(null);
        Assert.Equal((true, false, true), (card.CanAllowFullAccess, card.CanWithdrawFullAccess, card.HasError));
    }

    [Fact]
    public async Task Cancelling_the_install_preview_installs_nothing()
    {
        var page = Page();
        _files.OpenResult = Pack();
        await page.InstallCommand.ExecuteAsync(null);

        page.Preview!.CancelCommand.Execute(null);

        Assert.Null(page.Preview);
        Assert.Empty(page.Cards);
    }

    [Fact]
    public async Task A_file_that_is_not_a_plugin_is_reported_not_thrown()
    {
        var page = Page();
        var bad = Path.Combine(_work, "bad" + PluginPackage.Extension);
        Directory.CreateDirectory(_work);
        await File.WriteAllTextAsync(bad, "not a zip", TestContext.Current.CancellationToken);
        _files.OpenResult = bad;

        await page.InstallCommand.ExecuteAsync(null);

        Assert.Null(page.Preview);
        Assert.True(page.NoticeIsError);
        Assert.NotNull(page.Notice);
    }

    [Fact]
    public async Task Switching_on_asks_for_permissions_all_off_and_applies_the_answers()
    {
        var (page, card) = await Installed();
        var pending = _manager.Find(Id)!.PendingPermissions;
        Assert.NotEmpty(pending);

        card.ToggleCommand.Execute(null);

        var prompt = Assert.IsType<PermissionPromptViewModel>(page.Prompt);
        Assert.All(prompt.Rows, row => Assert.False(row.IsAllowed));
        Assert.Equal(pending.Count, prompt.Rows.Count);

        prompt.Rows[0].IsAllowed = true;
        await prompt.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(page.Prompt);
        Assert.True(card.IsEnabled);
        var answers = _manager.Find(Id)!.Answers;
        Assert.True(answers[prompt.Rows[0].Id]);
        Assert.All(prompt.Rows.Skip(1), row => Assert.False(answers[row.Id]));
    }

    [Fact]
    public async Task Cancelling_the_prompt_leaves_the_plugin_off()
    {
        var (page, card) = await Installed();

        card.ToggleCommand.Execute(null);
        page.Prompt!.CancelCommand.Execute(null);

        Assert.Null(page.Prompt);
        Assert.False(card.IsEnabled);
        Assert.False(_manager.Find(Id)!.Enabled);
    }

    [Fact]
    public async Task Removing_asks_first_and_can_delete_what_the_plugin_saved()
    {
        var (page, card) = await Installed();
        var data = Path.Combine(_root, "plugin-data", Id);
        Directory.CreateDirectory(data);

        card.AskRemoveCommand.Execute(null);
        Assert.True(card.IsConfirmingRemove);
        card.CancelRemoveCommand.Execute(null);
        Assert.Single(page.Cards);

        card.AskRemoveCommand.Execute(null);
        card.DeleteData = true;
        await card.ConfirmRemoveCommand.ExecuteAsync(null);

        Assert.Empty(page.Cards);
        Assert.False(Directory.Exists(data));
    }

    [Fact]
    public async Task Declared_settings_show_up_and_showing_them_stores_nothing()
    {
        var (page, card) = await Installed();
        var info = _manager.Find(Id)!;
        await _manager.EnableAsync(Id, AllAllowed(info));

        Assert.Equal(7, card.Fields.Count);
        Assert.Empty(_manager.Find(Id)!.Values); // the defaults are shown, not written
        Assert.False(page.NoticeIsError);

        var mode = card.Fields.OfType<ChoiceFieldViewModel>().Single();
        Assert.Equal("a", mode.Selected!.Id);
        mode.Selected = mode.Options[1];
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal("b", _manager.Find(Id)!.Values["mode"]);
    }

    [Fact]
    public void Every_permission_has_a_title_and_an_explanation()
    {
        foreach (var id in PluginPermissions.All.Append(PluginPermissions.Network("lyrics.example.com")))
        {
            Assert.NotEqual(id, PluginPermissionText.Title(id));
            Assert.NotEmpty(PluginPermissionText.Description(id));
        }
    }
}