using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Edits an AuthDef (the DataContext): request, collection, or folder auth (ADR 0036, ADR 0060).
/// </summary>
public class AuthEditor : UserControl
{
    public static readonly StyledProperty<string?> ParentAuthSummaryProperty =
        AvaloniaProperty.Register<AuthEditor, string?>(nameof(ParentAuthSummary));

    public string? ParentAuthSummary
    {
        get => GetValue(ParentAuthSummaryProperty);
        set => SetValue(ParentAuthSummaryProperty, value);
    }

    readonly ComboBox typePicker = new() { Name = "AuthTypePicker", Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
    readonly StackPanel inheritPanel = new() { Name = "InheritPanel", Margin = new Thickness(0, 12, 0, 0), Spacing = 4 };
    readonly TextBlock inheritNote = new() { Name = "InheritNote", TextWrapping = TextWrapping.Wrap };
    readonly TextBlock noAuthNote = new() { Name = "NoAuthNote", Text = "No authorization is sent.", Margin = new Thickness(0, 12, 0, 0) };

    readonly StackPanel bearerSection = new() { Name = "BearerSection", Margin = new Thickness(0, 12, 0, 0), Spacing = 6 };
    readonly VariableTextBox authTokenBox = new() { Name = "AuthTokenBox", Watermark = "Bearer token" };

    readonly StackPanel basicSection = new() { Name = "BasicSection", Margin = new Thickness(0, 12, 0, 0), Spacing = 6 };
    readonly VariableTextBox authUserBox = new() { Name = "AuthUserBox", Watermark = "Username" };
    readonly CheckBox showPasswordCheck = new() { Name = "ShowPasswordCheck", Content = "Show", Margin = new Thickness(8, 0, 0, 0) };
    readonly PasswordTextBox authPassMasked = new() { Name = "AuthPassMasked", PasswordChar = '•', Watermark = "Password" };
    readonly VariableTextBox authPassBox = new() { Name = "AuthPassBox", Watermark = "Password" };

    readonly StackPanel apiKeySection = new() { Name = "ApiKeySection", Margin = new Thickness(0, 12, 0, 0), Spacing = 6 };
    readonly VariableTextBox apiKeyNameBox = new() { Name = "ApiKeyNameBox", Watermark = "Header / Param name" };
    readonly VariableTextBox apiKeyValueBox = new() { Name = "ApiKeyValueBox", Watermark = "API key value" };
    readonly CheckBox apiKeyInQueryCheck = new() { Name = "ApiKeyInQueryCheck", Content = "Send in the query string instead of a header", Margin = new Thickness(0, 6, 0, 0) };

    AuthDef? currentAuth;

    static AuthEditor()
    {
        ParentAuthSummaryProperty.Changed.AddClassHandler<AuthEditor>((e, a) =>
        {
            if (e.currentAuth != null && a.NewValue is string summary)
                e.currentAuth.ParentAuthSummary = summary;
            e.UpdateVisibility();
        });
    }

    public AuthEditor()
    {
        inheritNote[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        noAuthNote[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

        inheritPanel.Children.Add(inheritNote);

        // Type Picker setup
        AutomationProperties.SetName(typePicker, "Auth type");
        typePicker.ItemsSource = RequestEditorViewModel.AuthTypes;
        typePicker.ItemTemplate = new FuncDataTemplate<AuthType>((t, _) => new TextBlock { Text = AuthTypeName(t) });
        typePicker.SelectionChanged += (_, _) =>
        {
            if (currentAuth != null && typePicker.SelectedItem is AuthType selected)
                currentAuth.Type = selected;
            UpdateVisibility();
        };

        // Bearer Section
        var tokenLabel = Label("Token");
        var tokenHelper = new TextBlock
        {
            Text = "Sent as the Authorization header: Bearer <token>.",
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0)
        };
        tokenHelper[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        AutomationProperties.SetName(authTokenBox, "Bearer token");
        authTokenBox.Bind(TextBox.TextProperty, new Binding(nameof(AuthDef.Token)) { Mode = BindingMode.TwoWay });
        bearerSection.Children.AddRange(new Control[] { tokenLabel, authTokenBox, tokenHelper });

        // Basic Section
        var userLabel = Label("Username");
        AutomationProperties.SetName(authUserBox, "Username");
        authUserBox.Bind(TextBox.TextProperty, new Binding(nameof(AuthDef.User)) { Mode = BindingMode.TwoWay });

        var passHeader = new DockPanel();
        DockPanel.SetDock(showPasswordCheck, Dock.Right);
        var passLabel = Label("Password");
        AutomationProperties.SetName(showPasswordCheck, "Show password");
        passHeader.Children.AddRange(new Control[] { showPasswordCheck, passLabel });

        AutomationProperties.SetName(authPassMasked, "Password");
        AutomationProperties.SetName(authPassBox, "Password");
        authPassMasked.Bind(TextBox.TextProperty, new Binding(nameof(AuthDef.Pass)) { Mode = BindingMode.TwoWay });
        authPassBox.Bind(TextBox.TextProperty, new Binding(nameof(AuthDef.Pass)) { Mode = BindingMode.TwoWay });

        var passPanel = new Panel();
        passPanel.Children.Add(authPassMasked);
        passPanel.Children.Add(authPassBox);

        showPasswordCheck.IsCheckedChanged += (_, _) =>
        {
            var show = showPasswordCheck.IsChecked == true;
            authPassMasked.IsVisible = !show;
            authPassBox.IsVisible = show;
        };
        authPassMasked.IsVisible = true;
        authPassBox.IsVisible = false;

        basicSection.Children.AddRange(new Control[] { userLabel, authUserBox, passHeader, passPanel });

        // API Key Section
        var keyLabel = Label("Key");
        AutomationProperties.SetName(apiKeyNameBox, "API key name");
        apiKeyNameBox.Bind(TextBox.TextProperty, new Binding(nameof(AuthDef.KeyName)) { Mode = BindingMode.TwoWay });
        var valLabel = Label("Value");
        AutomationProperties.SetName(apiKeyValueBox, "API key value");
        apiKeyValueBox.Bind(TextBox.TextProperty, new Binding(nameof(AuthDef.KeyValue)) { Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(apiKeyInQueryCheck, "Send in query");
        apiKeyInQueryCheck.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(AuthDef.InQuery)) { Mode = BindingMode.TwoWay });
        apiKeySection.Children.AddRange(new Control[] { keyLabel, apiKeyNameBox, valLabel, apiKeyValueBox, apiKeyInQueryCheck }); // #183

        var main = new StackPanel
        {
            Margin = new Thickness(8),
            MaxWidth = 480,
            HorizontalAlignment = HorizontalAlignment.Left,
            Spacing = 8,
            Children =
            {
                Label("Auth Type"),
                typePicker,
                inheritPanel,
                noAuthNote,
                bearerSection,
                basicSection,
                apiKeySection
            }
        };

        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = main
        };

        DataContextChanged += (_, _) => OnDataContextChanged();
    }

    static TextBlock Label(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        FontSize = 12,
        Margin = new Thickness(0, 4, 0, 2)
    };

    static string AuthTypeName(AuthType type) => type switch
    {
        AuthType.None => "No Auth",
        AuthType.Inherit => "Inherit auth from parent",
        AuthType.Bearer => "Bearer Token",
        AuthType.Basic => "Basic Auth",
        AuthType.ApiKey => "API Key",
        _ => type.ToString()
    };

    void OnDataContextChanged()
    {
        if (currentAuth != null)
            currentAuth.PropertyChanged -= OnAuthPropertyChanged;

        currentAuth = DataContext as AuthDef;

        if (currentAuth != null)
        {
            currentAuth.PropertyChanged += OnAuthPropertyChanged;
            if (ParentAuthSummary != null)
                currentAuth.ParentAuthSummary = ParentAuthSummary;
            typePicker.SelectedItem = currentAuth.Type;
        }

        UpdateVisibility();
    }

    void OnAuthPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AuthDef.Type))
        {
            if (currentAuth != null && (AuthType)typePicker.SelectedItem! != currentAuth.Type)
                typePicker.SelectedItem = currentAuth.Type;
            UpdateVisibility();
        }
        else if (e.PropertyName == nameof(AuthDef.ParentAuthSummary))
        {
            UpdateVisibility();
        }
    }

    void UpdateVisibility()
    {
        var type = currentAuth?.Type ?? (typePicker.SelectedItem is AuthType t ? t : AuthType.None);
        inheritPanel.IsVisible = type == AuthType.Inherit;
        if (inheritPanel.IsVisible)
            inheritNote.Text = currentAuth?.ParentAuthSummary ?? ParentAuthSummary ?? "No parent auth configured.";

        noAuthNote.IsVisible = type == AuthType.None;
        bearerSection.IsVisible = type == AuthType.Bearer;
        basicSection.IsVisible = type == AuthType.Basic;
        apiKeySection.IsVisible = type == AuthType.ApiKey;
    }
}
