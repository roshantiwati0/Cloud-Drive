using System.Windows.Controls;
using System.Windows.Input;
using CloudSSD.Desktop.ViewModels;

namespace CloudSSD.Desktop.Views;

public partial class GeminiChatView : UserControl
{
    public GeminiChatView()
    {
        InitializeComponent();
    }

    private void OnPromptKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && DataContext is GeminiChatViewModel vm)
        {
            e.Handled = true;
            if (vm.SendPromptCommand.CanExecute(null))
                vm.SendPromptCommand.Execute(null);
        }
    }
}
