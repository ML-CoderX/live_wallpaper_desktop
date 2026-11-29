using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Stillwall.Studio;

sealed partial class StudioWindow
{
    async Task DashboardPage()
    {
        using var response = JsonDocument.Parse(await Call("dashboard", "status"));
        var status = response.RootElement;
        var settings = status.GetProperty("settings").Deserialize<DashboardSettings>(Files.Json)!;
        Toggle("Developer Dashboard", settings.Enabled, enabled => Change("dashboard", "enable", enabled.ToString()));
        page.Children.Add(Label("Keep your workspace, clock, system monitor and GitHub contributions over any desktop background."));

        var workspace = Group("Workspace");
        foreach (string name in DashboardSettings.FolderNames)
        {
            var path = settings.Folders.GetValueOrDefault(name);
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var description = Label(path == null ? name : $"{name}  ·  {path}");
            description.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(description);
            var actions = Row(Button(path == null ? "Choose folder" : "Change", async () =>
            {
                if (await Folder() is string folder) await Change("dashboard", "folder", name, folder);
            }));
            if (path != null) actions.Children.Add(Button("Clear", () => Change("dashboard", "folder", name, "")));
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            workspace.Children.Add(row);
        }
        page.Children.Add(workspace);

        var repository = Group("Git branch");
        if (settings.Repository is string repo)
            repository.Children.Add(Label(repo));
        var repositoryButtons = Row(Button("Choose repository", async () =>
        {
            if (await Folder() is string folder) await Change("dashboard", "repository", folder);
        }));
        if (settings.Repository != null)
            repositoryButtons.Children.Add(Button("Clear", () => Change("dashboard", "repository", "")));
        repository.Children.Add(repositoryButtons);
        page.Children.Add(repository);

        var github = Group("GitHub Contributions");
        string? login = status.GetProperty("login").GetString();
        bool connected = status.GetProperty("connected").GetBoolean();
        string? error = status.GetProperty("error").GetString();
        if (login != null) github.Children.Add(Label("Signed in as " + login));
        if (error != null) github.Children.Add(Label(error));
        else if (connected && login == null) github.Children.Add(Label("The calendar loads when the dashboard is visible."));
        var githubButtons = Row(Button(connected ? "Reconnect GitHub" : "Connect GitHub", ConnectDashboardGitHub));
        if (connected)
        {
            githubButtons.Children.Add(Button("Refresh", async () =>
            {
                await Change("dashboard", "refresh");
                Show("Refresh requested. The dashboard updates when it is visible.");
            }));
            githubButtons.Children.Add(Button("Disconnect", () => Change("dashboard", "disconnect")));
        }
        github.Children.Add(githubButtons);
        github.Children.Add(Choice("History", ["3", "6", "12"], settings.Months.ToString(CultureInfo.InvariantCulture),
            months => Change("dashboard", "months", months)));
        page.Children.Add(github);
        page.Children.Add(Row(Button("Edit layout", () => EditDashboardLayout(settings)),
            Button("Reset layout", () => Change("dashboard", "reset"))));
    }

    async Task ConnectDashboardGitHub()
    {
        var password = new PasswordBox { Header = "GitHub access token", MinWidth = 360 };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(Label("Use a personal access token (classic) with no scopes for public contributions."));
        content.Children.Add(new HyperlinkButton { Content = "Create a GitHub token",
            NavigateUri = new Uri("https://github.com/settings/tokens/new") });
        content.Children.Add(password);
        var dialog = new ContentDialog { Title = "Connect GitHub", Content = content, XamlRoot = nav.XamlRoot,
            PrimaryButtonText = "Connect", CloseButtonText = "Cancel" };
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await Change("dashboard", "connect", password.Password);
        }
        finally { password.Password = ""; }
    }

    async Task EditDashboardLayout(DashboardSettings settings)
    {
        string[] labels = ["Workspace", "Clock", "System Monitor", "GitHub Contributions"];
        var selected = new ComboBox { Header = "Widget", ItemsSource = labels, MinWidth = 240 };
        var x = new Slider { Header = "From left edge (%)", StepFrequency = .5 };
        var y = new Slider { Header = "From top edge (%)", StepFrequency = .5 };
        void Select()
        {
            var widget = (DashboardWidget)selected.SelectedIndex;
            var frame = DashboardSettings.Frame(widget);
            var origin = settings.Position(widget);
            x.Maximum = (1 - frame.Width) * 100;
            y.Maximum = (1 - frame.Height) * 100;
            x.Value = origin.X * 100;
            y.Value = origin.Y * 100;
        }
        selected.SelectionChanged += (_, _) => Select();
        selected.SelectedIndex = 0;
        var content = new StackPanel { Spacing = 12, MinWidth = 320 };
        content.Children.Add(selected);
        content.Children.Add(x);
        content.Children.Add(y);
        var dialog = new ContentDialog { Title = "Edit dashboard layout", Content = content, XamlRoot = nav.XamlRoot,
            PrimaryButtonText = "Move widget", CloseButtonText = "Cancel" };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await Change("dashboard", "move", ((DashboardWidget)selected.SelectedIndex).ToString(),
                (x.Value / 100).ToString(CultureInfo.InvariantCulture), (y.Value / 100).ToString(CultureInfo.InvariantCulture));
    }
}
