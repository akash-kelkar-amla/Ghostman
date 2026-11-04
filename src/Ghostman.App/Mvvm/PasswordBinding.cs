using System.Windows;
using System.Windows.Controls;

namespace Ghostman.Mvvm;

/// <summary>Makes PasswordBox.Password bindable (WPF leaves it out on purpose; the value is plain text in the model anyway).</summary>
public static class PasswordBinding
{
    public static readonly DependencyProperty PasswordProperty = DependencyProperty.RegisterAttached("Password", typeof(string), typeof(PasswordBinding),
        // Default null, not "": binding an empty password must still raise the change that hooks the box up.
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnPasswordChanged));

    public static string GetPassword(DependencyObject d) => (string)d.GetValue(PasswordProperty);
    public static void SetPassword(DependencyObject d, string value) => d.SetValue(PasswordProperty, value);

    static void OnPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box) return;
        box.PasswordChanged -= OnBoxChanged;
        if (box.Password != (string?)e.NewValue) box.Password = (string?)e.NewValue ?? "";
        box.PasswordChanged += OnBoxChanged;
    }

    static void OnBoxChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        SetPassword(box, box.Password);
    }
}
