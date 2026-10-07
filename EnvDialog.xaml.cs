using System.Collections.ObjectModel;
using System.Windows;

namespace Ghostman;

public partial class EnvDialog : Window
{
    readonly ObservableCollection<Env> envs;

    public EnvDialog(ObservableCollection<Env> envs)
    {
        InitializeComponent();
        this.envs = envs;
        List.ItemsSource = envs;
        List.SelectedIndex = envs.Count > 0 ? 0 : -1;
    }

    void Add_Click(object s, RoutedEventArgs e)
    {
        if (NameBox.Text.Trim() == "") return;
        envs.Add(new Env { Name = NameBox.Text.Trim() });
        NameBox.Clear();
        List.SelectedIndex = envs.Count - 1;
    }

    void Del_Click(object s, RoutedEventArgs e) { if (List.SelectedItem is Env x) envs.Remove(x); }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e) { Grid.CommitEdit(); base.OnClosing(e); }
}
