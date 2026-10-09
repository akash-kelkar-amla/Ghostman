// WPF parses XAML through caches that are not safe when several test threads load windows at once (intermittent
// XamlParseException "The given key 'Orientation' was not present in the dictionary" in MainWindow.InitializeComponent),
// so tests run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
