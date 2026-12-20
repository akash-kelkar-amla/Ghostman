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
    public static readonly AttachedProperty<Func<AuthDef, Task<Ghostman.Core.Http.OAuth2TokenResult>>?> OAuth2TokenHandlerProperty =
        AvaloniaProperty.RegisterAttached<AuthEditor, Control, Func<AuthDef, Task<Ghostman.Core.Http.OAuth2TokenResult>>?>(
            "OAuth2TokenHandler", inherits: true);

    public static void SetOAuth2TokenHandler(Control control, Func<AuthDef, Task<Ghostman.Core.Http.OAuth2TokenResult>>? handler) =>
        control.SetValue(OAuth2TokenHandlerProperty, handler);

    public static Func<AuthDef, Task<Ghostman.Core.Http.OAuth2TokenResult>>? GetOAuth2TokenHandler(Control control) =>
        control.GetValue(OAuth2TokenHandlerProperty);

    public static readonly StyledProperty<string?> ParentAuthSummaryProperty =
        AvaloniaProperty.Register<AuthEditor, string?>(nameof(ParentAuthSummary));

    public string? ParentAuthSummary
    {
        get => GetValue(ParentAuthSummaryProperty);
        set => SetValue(ParentAuthSummaryProperty, value);
    }

    readonly ComboBox typePicker = new() { Name = "AuthTypePicker", HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBlock authTypeDescription = new() { Name = "AuthTypeDescriptionText", TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
    readonly StackPanel inheritPanel = new() { Name = "InheritPanel", Margin = new Thickness(0), Spacing = 4 };
    readonly TextBlock inheritNote = new() { Name = "InheritNote", TextWrapping = TextWrapping.Wrap };
    readonly TextBlock noAuthNote = new() { Name = "NoAuthNote", Text = "No authorization is sent.", Margin = new Thickness(0) };

    readonly StackPanel bearerSection = new() { Name = "BearerSection", Margin = new Thickness(0), Spacing = 6, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left };
    readonly VariableTextBox authTokenBox = new() { Name = "AuthTokenBox", Watermark = "Bearer token", MinWidth = 340 };

    readonly StackPanel basicSection = new() { Name = "BasicSection", Margin = new Thickness(0), Spacing = 6, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left };
    readonly VariableTextBox authUserBox = new() { Name = "AuthUserBox", Watermark = "Username", MinWidth = 340 };
    readonly CheckBox showPasswordCheck = new() { Name = "ShowPasswordCheck", Content = "Show", Margin = new Thickness(8, 0, 0, 0) };
    readonly PasswordTextBox authPassMasked = new() { Name = "AuthPassMasked", PasswordChar = '•', Watermark = "Password", MinWidth = 340 };
    readonly VariableTextBox authPassBox = new() { Name = "AuthPassBox", Watermark = "Password", MinWidth = 340 };

    readonly StackPanel apiKeySection = new() { Name = "ApiKeySection", Margin = new Thickness(0), Spacing = 6, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left };
    readonly VariableTextBox apiKeyNameBox = new() { Name = "ApiKeyNameBox", Watermark = "Header / Param name", MinWidth = 340 };
    readonly VariableTextBox apiKeyValueBox = new() { Name = "ApiKeyValueBox", Watermark = "API key value", MinWidth = 340 };
    readonly CheckBox apiKeyInQueryCheck = new() { Name = "ApiKeyInQueryCheck", Content = "Send in the query string instead of a header", Margin = new Thickness(0, 4, 0, 0) };

    readonly StackPanel oauth1Section = new() { Name = "OAuth1Section", Margin = new Thickness(0), Spacing = 8 };
    readonly StackPanel oauth2Section = new() { Name = "OAuth2Section", Margin = new Thickness(0), Spacing = 8 };
    readonly StackPanel digestSection = new() { Name = "DigestSection", Margin = new Thickness(0), Spacing = 8 };
    readonly StackPanel awsSection = new() { Name = "AwsSection", Margin = new Thickness(0), Spacing = 8 };
    readonly StackPanel ntlmSection = new() { Name = "NtlmSection", Margin = new Thickness(0), Spacing = 8 };
    readonly StackPanel hawkSection = new() { Name = "HawkSection", Margin = new Thickness(0), Spacing = 8 };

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
        authTypeDescription[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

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
        var tokenLabel = FirstLabel("Token");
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
        var userLabel = FirstLabel("Username");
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
        var keyLabel = FirstLabel("Key");
        AutomationProperties.SetName(apiKeyNameBox, "API key name");
        apiKeyNameBox.Bind(TextBox.TextProperty, new Binding(nameof(AuthDef.KeyName)) { Mode = BindingMode.TwoWay });
        var valLabel = Label("Value");
        AutomationProperties.SetName(apiKeyValueBox, "API key value");
        apiKeyValueBox.Bind(TextBox.TextProperty, new Binding(nameof(AuthDef.KeyValue)) { Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(apiKeyInQueryCheck, "Send in query");
        apiKeyInQueryCheck.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(AuthDef.InQuery)) { Mode = BindingMode.TwoWay });
        apiKeySection.Children.AddRange(new Control[] { keyLabel, apiKeyNameBox, valLabel, apiKeyValueBox, apiKeyInQueryCheck }); // #183

        BuildOAuth1Section();
        BuildOAuth2Section();
        BuildDigestSection();
        BuildAwsSection();
        BuildNtlmSection();
        BuildHawkSection();

        var leftPane = new StackPanel
        {
            Margin = new Thickness(12),
            Spacing = 6,
            Children =
            {
                FirstLabel("Auth Type"),
                typePicker,
                authTypeDescription
            }
        };

        var divider = new Border
        {
            Width = 1,
            Margin = new Thickness(0, 10)
        };
        divider[!Border.BackgroundProperty] = this.GetResourceObservable("BorderBrush").ToBinding();

        var rightPanel = new StackPanel
        {
            Margin = new Thickness(16, 12, 12, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children =
            {
                inheritPanel,
                noAuthNote,
                bearerSection,
                basicSection,
                apiKeySection,
                oauth1Section,
                oauth2Section,
                digestSection,
                awsSection,
                ntlmSection,
                hawkSection
            }
        };

        var rightScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = rightPanel
        };

        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("240,1,*")
        };
        Grid.SetColumn(leftPane, 0);
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(rightScroll, 2);
        root.Children.Add(leftPane);
        root.Children.Add(divider);
        root.Children.Add(rightScroll);

        Content = root;

        DataContextChanged += (_, _) => OnDataContextChanged();
    }

    static TextBlock FirstLabel(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        FontSize = 12,
        Margin = new Thickness(0, 0, 0, 2)
    };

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
        AuthType.OAuth1 => "OAuth 1.0",
        AuthType.OAuth2 => "OAuth 2.0",
        AuthType.Digest => "Digest Auth",
        AuthType.Aws => "AWS Signature",
        AuthType.Ntlm => "NTLM Authentication",
        AuthType.Hawk => "Hawk Authentication",
        _ => type.ToString()
    };

    static (StackPanel Left, StackPanel Right) TwoColumnGrid(StackPanel host)
    {
        var left = new StackPanel { Spacing = 4 };
        var right = new StackPanel { Spacing = 4 };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,24,*"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        host.Children.Add(grid);
        return (left, right);
    }

    static VariableTextBox VarField(StackPanel section, string label, string name, string property, bool isFirst = false, string? watermark = null)
    {
        section.Children.Add(isFirst ? FirstLabel(label) : Label(label));
        var box = new VariableTextBox { Name = name, Watermark = watermark ?? label, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(box, label);
        box.Bind(TextBox.TextProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        section.Children.Add(box);
        return box;
    }

    static ComboBox ComboField(StackPanel section, string label, string name, string property, string[] items, bool isFirst = false)
    {
        section.Children.Add(isFirst ? FirstLabel(label) : Label(label));
        var combo = new ComboBox { Name = name, HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = items };
        AutomationProperties.SetName(combo, label);
        combo.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        section.Children.Add(combo);
        return combo;
    }

    static CheckBox CheckField(StackPanel section, string label, string name, string property)
    {
        var check = new CheckBox { Name = name, Content = label, Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetName(check, label);
        check.Bind(ToggleButton.IsCheckedProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        section.Children.Add(check);
        return check;
    }

    void BuildOAuth1Section()
    {
        var (col1, col2) = TwoColumnGrid(oauth1Section);
        ComboField(col1, "Signature Method", "OAuth1SigMethodPicker", nameof(AuthDef.OAuth1SignatureMethod), ["HMAC-SHA1", "HMAC-SHA256", "PLAINTEXT"], isFirst: true);
        VarField(col1, "Consumer Key", "OAuth1ConsumerKeyBox", nameof(AuthDef.OAuth1ConsumerKey));
        VarField(col1, "Consumer Secret", "OAuth1ConsumerSecretBox", nameof(AuthDef.OAuth1ConsumerSecret));
        VarField(col1, "Access Token", "OAuth1TokenBox", nameof(AuthDef.OAuth1Token));
        VarField(col1, "Token Secret", "OAuth1TokenSecretBox", nameof(AuthDef.OAuth1TokenSecret));
        VarField(col1, "Realm (optional)", "OAuth1RealmBox", nameof(AuthDef.OAuth1Realm));

        VarField(col2, "Callback URL (optional)", "OAuth1CallbackBox", nameof(AuthDef.OAuth1CallbackUrl), isFirst: true);
        VarField(col2, "Verifier (optional)", "OAuth1VerifierBox", nameof(AuthDef.OAuth1Verifier));
        VarField(col2, "Timestamp (optional)", "OAuth1TimestampBox", nameof(AuthDef.OAuth1Timestamp));
        VarField(col2, "Nonce (optional)", "OAuth1NonceBox", nameof(AuthDef.OAuth1Nonce));
        VarField(col2, "Version", "OAuth1VersionBox", nameof(AuthDef.OAuth1Version));
        CheckField(col2, "Add authorization data to Authorization header", "OAuth1HeaderCheck", nameof(AuthDef.OAuth1AddParamsToHeader));
        CheckField(col2, "Add empty parameters to signature", "OAuth1EmptyParamsCheck", nameof(AuthDef.OAuth1AddEmptyParamsToSign));
        CheckField(col2, "Include body hash (oauth_body_hash)", "OAuth1BodyHashCheck", nameof(AuthDef.OAuth1IncludeBodyHash));
    }

    void BuildOAuth2Section()
    {
        var (col1, col2) = TwoColumnGrid(oauth2Section);
        VarField(col1, "Access Token", "OAuth2AccessTokenBox", nameof(AuthDef.OAuth2AccessToken), isFirst: true);
        VarField(col1, "Header Prefix", "OAuth2HeaderPrefixBox", nameof(AuthDef.OAuth2HeaderPrefix));
        ComboField(col1, "Add Token To", "OAuth2AddToPicker", nameof(AuthDef.OAuth2AddTokenTo), ["Header", "Query"]);
        ComboField(col1, "Grant Type", "OAuth2GrantTypePicker", nameof(AuthDef.OAuth2GrantType),
            ["authorization_code", "authorization_code_with_pkce", "client_credentials", "password_credentials", "implicit", "refresh_token"]);
        VarField(col1, "Auth URL", "OAuth2AuthUrlBox", nameof(AuthDef.OAuth2AuthUrl));
        VarField(col1, "Access Token URL", "OAuth2TokenUrlBox", nameof(AuthDef.OAuth2TokenUrl));
        VarField(col1, "Refresh Token", "OAuth2RefreshTokenBox", nameof(AuthDef.OAuth2RefreshToken));

        VarField(col2, "Client ID", "OAuth2ClientIdBox", nameof(AuthDef.OAuth2ClientId), isFirst: true);
        VarField(col2, "Client Secret", "OAuth2ClientSecretBox", nameof(AuthDef.OAuth2ClientSecret));
        VarField(col2, "Scope", "OAuth2ScopeBox", nameof(AuthDef.OAuth2Scope));
        VarField(col2, "Callback URL", "OAuth2RedirectUrlBox", nameof(AuthDef.OAuth2RedirectUrl));
        VarField(col2, "State", "OAuth2StateBox", nameof(AuthDef.OAuth2State));
        VarField(col2, "Username (Password Grant)", "OAuth2UsernameBox", nameof(AuthDef.OAuth2Username));
        VarField(col2, "Password (Password Grant)", "OAuth2PasswordBox", nameof(AuthDef.OAuth2Password));
        ComboField(col2, "Client Authentication", "OAuth2ClientAuthPicker", nameof(AuthDef.OAuth2ClientAuth), ["header", "body"]);

        var status = new TextBlock { Name = "OAuth2TokenStatus", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        status[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        var btn = new Button { Name = "OAuth2GetTokenButton", Content = "Get New Access Token" };
        btn.Click += async (_, _) =>
        {
            if (currentAuth == null) return;
            status.Text = "Requesting token...";
            var handler = GetOAuth2TokenHandler(this);
            var res = handler != null
                ? await handler(currentAuth)
                : await Ghostman.Core.Http.OAuth2TokenClient.RequestTokenAsync(currentAuth, null);
            if (res.Success)
            {
                currentAuth.OAuth2AccessToken = res.AccessToken;
                if (!string.IsNullOrWhiteSpace(res.TokenType)) currentAuth.OAuth2HeaderPrefix = res.TokenType;
                if (!string.IsNullOrWhiteSpace(res.RefreshToken)) currentAuth.OAuth2RefreshToken = res.RefreshToken;
                status.Text = "Token updated.";
            }
            else
            {
                status.Text = res.Error;
            }
        };
        oauth2Section.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { btn, status } });
    }

    void BuildDigestSection()
    {
        var (col1, col2) = TwoColumnGrid(digestSection);
        VarField(col1, "Username", "DigestUserBox", nameof(AuthDef.User), isFirst: true);
        VarField(col1, "Password", "DigestPassBox", nameof(AuthDef.Pass));
        VarField(col1, "Realm (optional)", "DigestRealmBox", nameof(AuthDef.DigestRealm));
        VarField(col1, "Nonce (optional)", "DigestNonceBox", nameof(AuthDef.DigestNonce));
        ComboField(col1, "Algorithm", "DigestAlgorithmPicker", nameof(AuthDef.DigestAlgorithm), ["MD5", "MD5-sess", "SHA-256", "SHA-256-sess", "SHA-512-256", "SHA-512-256-sess"]);

        VarField(col2, "qop (optional)", "DigestQopBox", nameof(AuthDef.DigestQop), isFirst: true);
        VarField(col2, "Nonce Count (optional)", "DigestNcBox", nameof(AuthDef.DigestNonceCount));
        VarField(col2, "Client Nonce (optional)", "DigestCnonceBox", nameof(AuthDef.DigestClientNonce));
        VarField(col2, "Opaque (optional)", "DigestOpaqueBox", nameof(AuthDef.DigestOpaque));
        CheckField(col2, "Disable automatic retry on 401 challenge", "DigestDisableRetryCheck", nameof(AuthDef.DigestDisableRetry));
    }

    void BuildAwsSection()
    {
        var (col1, col2) = TwoColumnGrid(awsSection);
        VarField(col1, "AccessKey", "AwsAccessKeyBox", nameof(AuthDef.AwsAccessKey), isFirst: true);
        VarField(col1, "SecretKey", "AwsSecretKeyBox", nameof(AuthDef.AwsSecretKey));
        VarField(col1, "AWS Region", "AwsRegionBox", nameof(AuthDef.AwsRegion));

        VarField(col2, "Service Name", "AwsServiceBox", nameof(AuthDef.AwsService), isFirst: true);
        VarField(col2, "Session Token (optional)", "AwsSessionTokenBox", nameof(AuthDef.AwsSessionToken));
        CheckField(col2, "Add authorization data to query params (presigned URL)", "AwsAddToQueryCheck", nameof(AuthDef.AwsAddToQuery));
    }

    void BuildNtlmSection()
    {
        var (col1, col2) = TwoColumnGrid(ntlmSection);
        VarField(col1, "Username", "NtlmUserBox", nameof(AuthDef.User), isFirst: true);
        VarField(col1, "Password", "NtlmPassBox", nameof(AuthDef.Pass));

        VarField(col2, "Domain (optional)", "NtlmDomainBox", nameof(AuthDef.NtlmDomain), isFirst: true);
        VarField(col2, "Workstation (optional)", "NtlmWorkstationBox", nameof(AuthDef.NtlmWorkstation));
    }

    void BuildHawkSection()
    {
        var (col1, col2) = TwoColumnGrid(hawkSection);
        VarField(col1, "Hawk Auth ID", "HawkIdBox", nameof(AuthDef.HawkId), isFirst: true);
        VarField(col1, "Hawk Auth Key", "HawkKeyBox", nameof(AuthDef.HawkKey));
        ComboField(col1, "Algorithm", "HawkAlgorithmPicker", nameof(AuthDef.HawkAlgorithm), ["sha256", "sha1"]);
        VarField(col1, "User (optional)", "HawkUserBox", nameof(AuthDef.HawkUser));
        VarField(col1, "Timestamp (optional)", "HawkTimestampBox", nameof(AuthDef.HawkTimestamp));

        VarField(col2, "Nonce (optional)", "HawkNonceBox", nameof(AuthDef.HawkNonce), isFirst: true);
        VarField(col2, "ext (optional)", "HawkExtBox", nameof(AuthDef.HawkExt));
        VarField(col2, "app (optional)", "HawkAppBox", nameof(AuthDef.HawkApp));
        VarField(col2, "dlg (optional)", "HawkDlgBox", nameof(AuthDef.HawkDlg));
        CheckField(col2, "Include payload hash", "HawkPayloadHashCheck", nameof(AuthDef.HawkIncludePayloadHash));
    }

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
        authTypeDescription.Text = RequestEditorViewModel.AuthTypeDescription(type);
        inheritPanel.IsVisible = type == AuthType.Inherit;
        if (inheritPanel.IsVisible)
            inheritNote.Text = currentAuth?.ParentAuthSummary ?? ParentAuthSummary ?? "No parent auth configured.";

        noAuthNote.IsVisible = type == AuthType.None;
        bearerSection.IsVisible = type == AuthType.Bearer;
        basicSection.IsVisible = type == AuthType.Basic;
        apiKeySection.IsVisible = type == AuthType.ApiKey;
        oauth1Section.IsVisible = type == AuthType.OAuth1;
        oauth2Section.IsVisible = type == AuthType.OAuth2;
        digestSection.IsVisible = type == AuthType.Digest;
        awsSection.IsVisible = type == AuthType.Aws;
        ntlmSection.IsVisible = type == AuthType.Ntlm;
        hawkSection.IsVisible = type == AuthType.Hawk;
    }
}
