namespace NetworkDiagnostics;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowError("Something went wrong", e.Exception);

        try
        {
            Application.Run(new MainForm(AppServices.CreateDefault()));
        }
        catch (Exception ex)
        {
            ShowError("Network Diagnostics could not start", ex);
        }
    }

    private static void ShowError(string title, Exception ex) =>
        MessageBox.Show(
            $"{title}.\r\n\r\n{ex.Message}\r\n\r\nDetails:\r\n{ex}",
            $"Network Diagnostics - {title}",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
}
