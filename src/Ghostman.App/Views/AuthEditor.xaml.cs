using System.Collections;
using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Views;

/// <summary>The auth fields of a request, a collection or a folder (ADR 0036); the DataContext is the AuthDef being edited.</summary>
public partial class AuthEditor : UserControl
{
    /// <summary>The auth types offered; a collection leaves out Inherit, having nothing above it.</summary>
    public static readonly DependencyProperty TypesProperty = DependencyProperty.Register(
        nameof(Types), typeof(IEnumerable), typeof(AuthEditor), new PropertyMetadata(RequestEditorViewModel.AuthTypes));

    public static readonly DependencyProperty ParentAuthSummaryProperty = DependencyProperty.Register(
        nameof(ParentAuthSummary), typeof(string), typeof(AuthEditor), new PropertyMetadata(null, (d, e) =>
        {
            if (d is AuthEditor editor && editor.DataContext is AuthDef auth && e.NewValue is string s)
                auth.ParentAuthSummary = s;
        }));

    public AuthEditor()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is AuthDef auth && ParentAuthSummary != null)
                auth.ParentAuthSummary = ParentAuthSummary;
        };
    }

    public IEnumerable Types { get => (IEnumerable)GetValue(TypesProperty); set => SetValue(TypesProperty, value); }
    public string? ParentAuthSummary { get => (string?)GetValue(ParentAuthSummaryProperty); set => SetValue(ParentAuthSummaryProperty, value); }

    async void OnGetOAuth2TokenClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AuthDef auth) return;
        OAuth2TokenStatus.Text = "Requesting token...";
        var result = await Ghostman.Core.Http.OAuth2TokenClient.RequestTokenAsync(auth, null);
        if (result.Success)
        {
            auth.OAuth2AccessToken = result.AccessToken;
            if (!string.IsNullOrWhiteSpace(result.TokenType)) auth.OAuth2HeaderPrefix = result.TokenType;
            if (!string.IsNullOrWhiteSpace(result.RefreshToken)) auth.OAuth2RefreshToken = result.RefreshToken;
            OAuth2TokenStatus.Text = "Token updated.";
        }
        else
        {
            OAuth2TokenStatus.Text = result.Error;
        }
    }
}
