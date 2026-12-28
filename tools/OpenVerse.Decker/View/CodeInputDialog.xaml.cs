using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVerse.Common;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public partial class CodeInputDialog : UserControl
{
    private readonly InternalDeckBuilder _builder;
    private readonly CancellationTokenSource _closed = new();

    private bool _searching;

    public event Action<Deck>? Found;
    public event Action? Cancelled;

    public CodeInputDialog(InternalDeckBuilder builder)
    {
        InitializeComponent();
        _builder = builder;
        Loaded += (_, _) => InputBox.Focus();
        Unloaded += (_, _) => _closed.Cancel();
    }

    private async Task Search()
    {
        if (_searching || InputBox.Text.Trim().Length == 0)
        {
            return;
        }
        _searching = true;
        InputBox.IsReadOnly = true;
        CreateButton.IsEnabled = false;
        ProblemText.Text = "";
        SearchingText.Visibility = Visibility.Visible;
        try
        {
            var text = InputBox.Text;
            var (deck, problemKey) = await Task.Run(() => _builder.FromCode(text, _closed.Token));
            if (_closed.IsCancellationRequested)
            {
                return;
            }
            if (deck is not null)
            {
                Found?.Invoke(deck);
                return;
            }
            ProblemText.Text = I18n.Text(problemKey);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e)
        {
            App.LogError(e);
            ProblemText.Text = I18n.Format("StartFailed", e.Message);
        }
        finally
        {
            _searching = false;
            InputBox.IsReadOnly = false;
            CreateButton.IsEnabled = true;
            SearchingText.Visibility = Visibility.Collapsed;
        }
        InputBox.Focus();
        InputBox.SelectAll();
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        CreateButton.IsEnabled = InputBox.Text.Trim().Length > 0;
        ProblemText.Text = "";
    }

    private async void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await Search();
        }
    }

    private async void CreateButton_Click(object sender, RoutedEventArgs e) => await Search();

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Cancelled?.Invoke();
}
