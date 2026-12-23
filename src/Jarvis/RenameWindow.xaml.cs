using System.Windows;

namespace Jarvis;

public partial class RenameWindow : Window
{
    private readonly string _path;

    public RenameWindow(string path)
    {
        _path = path;
        InitializeComponent();
        Theme.Dress(this);
        NewName.Text = Path.GetFileNameWithoutExtension(path);
        Loaded += (_, _) => { NewName.Focus(); NewName.SelectAll(); };
    }

    private void RenameClick(object sender, RoutedEventArgs e)
    {
        Problem.Text = ClipLibrary.Rename(_path, NewName.Text) ?? "";
        if (Problem.Text == "") DialogResult = true;
    }
}
