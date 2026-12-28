using System.Windows;
using System.Windows.Controls;

namespace OpenVerse.Decker.View;

public partial class ConfirmDialog : UserControl
{
    public event Action? Cancelled;

    public ConfirmDialog(
        string message, (string LabelKey, Action Chosen)[] choices, string cancelKey = "CancelButton", bool firstIsMain = false)
    {
        InitializeComponent();
        MessageText.Text = message;
        foreach (var (labelKey, chosen) in choices)
        {
            AddButton(labelKey, chosen);
        }
        if (firstIsMain)
        {
            ((Button)Buttons.Children[0]).SetResourceReference(StyleProperty, "MainButton");
        }
        var cancel = AddButton(cancelKey, () => Cancelled?.Invoke());
        // Enter must not pick anything by accident, and must not press the button behind the dialog again
        Loaded += (_, _) => cancel.Focus();
    }

    private Button AddButton(string labelKey, Action clicked)
    {
        var button = new Button { Padding = new(16, 7, 16, 7), Margin = new(8, 0, 0, 0) };
        button.SetResourceReference(ContentProperty, labelKey);
        button.Click += (_, _) => clicked();
        Buttons.Children.Add(button);
        return button;
    }
}
