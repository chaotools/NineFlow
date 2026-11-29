using System.Windows;
using NineFlow.Core;

namespace NineFlow.Wpf;

public partial class UpdateMirrorDialog : Window
{
    public UpdateMirrorDialog(string currentTemplate)
    {
        InitializeComponent();
        Title = UiText.T("dialog.updateMirror.title");
        IntroText.Text = UiText.T("dialog.updateMirror.text");
        HintText.Text = UiText.T("dialog.updateMirror.hint");
        ConfirmButton.Content = UiText.T("button.confirm");
        CancelButton.Content = UiText.T("button.cancel");
        MirrorBox.Text = currentTemplate;
        Loaded += (_, _) =>
        {
            MirrorBox.Focus();
            MirrorBox.SelectAll();
        };
    }

    public string MirrorTemplate => MirrorBox.Text.Trim();

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!UpdateService.TryNormalizeMirrorTemplate(MirrorTemplate, out _, out string error))
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
