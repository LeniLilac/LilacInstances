using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using Forms = System.Windows.Forms;

namespace LilacInstances.Control;

/// <summary>Pastes through the instance's own clipboard, which RDP keeps separate from the owner's, then puts its text back.</summary>
internal static class Clipboard
{
    public static void Paste(string text, Action pressPaste)
    {
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                string previous = Forms.Clipboard.GetText();
                Forms.Clipboard.SetDataObject(text, copy: true, retryTimes: 20, retryDelay: 25);
                pressPaste();
                Thread.Sleep(250); // Apps read the clipboard a little after Ctrl+V.
                if (previous.Length > 0) Forms.Clipboard.SetDataObject(previous, copy: true, retryTimes: 20, retryDelay: 25);
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
