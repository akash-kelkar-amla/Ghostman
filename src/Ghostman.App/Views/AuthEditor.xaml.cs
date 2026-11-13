using System.Collections;
using System.Windows;
using System.Windows.Controls;
using Ghostman.ViewModels;

namespace Ghostman.Views;

/// <summary>The auth fields of a request, a collection or a folder (ADR 0036); the DataContext is the AuthDef being edited.</summary>
public partial class AuthEditor : UserControl
{
    /// <summary>The auth types offered; a collection leaves out Inherit, having nothing above it.</summary>
    public static readonly DependencyProperty TypesProperty = DependencyProperty.Register(
        nameof(Types), typeof(IEnumerable), typeof(AuthEditor), new PropertyMetadata(RequestEditorViewModel.AuthTypes));

    public AuthEditor() => InitializeComponent();

    public IEnumerable Types { get => (IEnumerable)GetValue(TypesProperty); set => SetValue(TypesProperty, value); }
}
