using Android.Content;
using Android.Print;
using WebView = Android.Webkit.WebView;
using WebViewClient = Android.Webkit.WebViewClient;

namespace FarmInventory.Mobile;

static class AndroidReportPrinter
{
    static WebView? printView;

    public static void Print(string title, string html)
    {
        var activity = Platform.CurrentActivity ?? throw new InvalidOperationException("The print window is unavailable.");
        var manager = (PrintManager?)activity.GetSystemService(Context.PrintService)
            ?? throw new InvalidOperationException("No Android print service is available.");
        printView?.Dispose();
        printView = new WebView(activity);
        printView.SetWebViewClient(new PrintClient(title, manager));
        printView.LoadDataWithBaseURL(null, html, "text/html", "UTF-8", null);
    }

    sealed class PrintClient(string title, PrintManager manager) : WebViewClient
    {
        bool submitted;
        public override void OnPageFinished(WebView? view, string? url)
        {
            if (submitted || view is null) return;
            submitted = true;
            manager.Print(title, view.CreatePrintDocumentAdapter(title), new PrintAttributes.Builder().Build());
        }
    }
}
