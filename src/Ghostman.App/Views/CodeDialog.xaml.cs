using System.Windows;
using Ghostman.ViewModels;

namespace Ghostman.Views;

public partial class CodeDialog : Window
{
    public CodeDialog(CodeViewModel vm)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        vm.CopyToClipboard = Clipboard.SetText;
        DataContext = vm;
    }
}
