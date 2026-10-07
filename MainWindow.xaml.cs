using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Ghostman;

public partial class MainWindow : Window
{
    readonly AppData data = Store.Load();
    RequestDef? origin;   // saved request being edited; null for a fresh/history request
    Collection? originCol;

    public MainWindow()
    {
        InitializeComponent();
        Tree.DataContext = HistoryList.DataContext = data;
        EnvBox.ItemsSource = data.Envs;
        EnvBox.SelectedItem = data.Envs.FirstOrDefault(e => e.Name == data.ActiveEnv);
        Load(new RequestDef());
        Closing += (_, _) => Store.Save(data);
    }

    Env? Env => EnvBox.SelectedItem as Env;
    RequestDef Current => (RequestDef)Editor.DataContext;

    static T Clone<T>(T x) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(x))!;

    void Load(RequestDef r, RequestDef? from = null, Collection? col = null)
    {
        origin = from; originCol = col;
        Editor.DataContext = Clone(r); // edit a copy; Save writes it back
    }

    async void Send_Click(object s, RoutedEventArgs e)
    {
        var req = Current;
        SendBtn.IsEnabled = false; StatusText.Text = "Sending...";
        var r = await Sender.SendAsync(req, Env);
        SendBtn.IsEnabled = true;
        StatusText.Text = r.Error != null ? $"Error: {r.Error}  ({r.Ms} ms)" : $"{r.Status} {r.Reason}   {r.Ms} ms   {r.Size} B";
        RespBody.Text = r.Body; RespHeaders.Text = r.Headers;

        data.History.Insert(0, Clone(req));
        while (data.History.Count > 100) data.History.RemoveAt(data.History.Count - 1);
    }

    void Save_Click(object s, RoutedEventArgs e)
    {
        var copy = Clone(Current);
        if (copy.Name == "") copy.Name = copy.Url;
        if (origin != null && originCol != null && originCol.Requests.Contains(origin))
            originCol.Requests[originCol.Requests.IndexOf(origin)] = copy;
        else
        {
            var col = Tree.SelectedItem as Collection ?? data.Collections.FirstOrDefault();
            if (col == null) { MessageBox.Show("Add a collection first."); return; }
            col.Requests.Add(copy);
            originCol = col;
        }
        origin = copy;
    }

    void Tree_Selected(object s, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not RequestDef r) return;
        Load(r, r, data.Collections.First(c => c.Requests.Contains(r)));
    }

    void History_Selected(object s, SelectionChangedEventArgs e)
    {
        if (HistoryList.SelectedItem is RequestDef r) Load(r);
    }

    void AddCollection_Click(object s, RoutedEventArgs e)
    {
        if (NewColName.Text.Trim() == "") return;
        data.Collections.Add(new Collection { Name = NewColName.Text.Trim() });
        NewColName.Clear();
    }

    void Delete_Click(object s, RoutedEventArgs e)
    {
        switch (Tree.SelectedItem)
        {
            case Collection c: data.Collections.Remove(c); break;
            case RequestDef r: data.Collections.First(c => c.Requests.Contains(r)).Requests.Remove(r); break;
        }
        origin = null; originCol = null;
    }

    void EnvBox_Changed(object s, SelectionChangedEventArgs e) => data.ActiveEnv = Env?.Name ?? "";

    void EditEnv_Click(object s, RoutedEventArgs e)
    {
        var sel = Env?.Name;
        new EnvDialog(data.Envs) { Owner = this }.ShowDialog();
        EnvBox.ItemsSource = null; EnvBox.ItemsSource = data.Envs; // refresh names
        EnvBox.SelectedItem = data.Envs.FirstOrDefault(x => x.Name == sel) ?? data.Envs.FirstOrDefault();
    }
}
