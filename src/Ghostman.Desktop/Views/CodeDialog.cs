using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// The </> dialog (charter area 14), as the WPF CodeDialog: the request written as cURL, PowerShell, C# or fetch, with
/// variables filled in, and Copy. Esc closes it.
/// </summary>
public sealed class CodeDialog : Window
{
    public CodeDialog(CodeViewModel vm)
    {
        Title = "Code";
        Width = 720;
        Height = 440;
        CanMinimize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DataContext = vm;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();
        vm.CopyToClipboard = text => Clipboard?.SetTextAsync(text);

        var language = new ComboBox
        {
            Name = "CodeLanguagePicker",
            Width = 180,
            ItemsSource = CodeViewModel.Languages,
            [!ComboBox.SelectedItemProperty] = new Binding(nameof(CodeViewModel.Language)) { Mode = BindingMode.TwoWay },
        };
        Avalonia.Automation.AutomationProperties.SetName(language, "Language");
        var copy = new Button { Name = "CopyCodeButton", Content = "Copy", Command = vm.CopyCommand };
        ToolTip.SetTip(copy, "Copy code");
        var notice = new TextBlock { Name = "CodeNotice", Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center };
        notice[!TextBlock.TextProperty] = new Binding(nameof(CodeViewModel.Notice));
        notice[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(copy, Dock.Right);
        DockPanel.SetDock(notice, Dock.Right);
        top.Children.AddRange([copy, notice, language]);

        var hint = new TextBlock
        {
            Text = "Variables are filled in from the selected environment, so the code may contain secrets.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        };
        hint[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

        var code = new TextBox
        {
            Name = "CodeText",
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            VerticalContentAlignment = VerticalAlignment.Top,
            [!TextBox.TextProperty] = new Binding(nameof(CodeViewModel.Code)) { Mode = BindingMode.OneWay },
            [!TextBox.FontFamilyProperty] = this.GetResourceObservable("EditorFont").ToBinding(),
        };
        Avalonia.Automation.AutomationProperties.SetName(code, "Code");

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(hint, Dock.Bottom);
        panel.Children.AddRange([top, hint, code]);
        Content = panel;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }
}
