using System.Net;
using System.Text;
using FarmInventory.Shared;

namespace FarmInventory.Mobile;

public sealed partial class InventoryPage
{
    async Task ShowReportsAsync()
    {
        var picker = new Picker { Title = "Choose report", ItemsSource = new[] { "Consumables", "Stock history" } };
        var print = PrimaryButton("Print");
        var report = Stack(7);
        var page = FormPage("Reports", picker, print, report);
        string[] headers = [];
        string[][] rows = [];
        int displayed = 0;
        Func<string[], View>? render = null;
        var more = SecondaryButton("Show more rows");
        void AddReportRows()
        {
            report.Children.Remove(more);
            if (render is null) return;
            int next = Math.Min(displayed + 40, rows.Length);
            for (; displayed < next; displayed++) report.Children.Add(render(rows[displayed]));
            if (displayed < rows.Length) report.Children.Add(more);
        }
        more.Clicked += (_, _) => AddReportRows();
        print.IsEnabled = false;
        picker.SelectedIndexChanged += (_, _) =>
        {
            report.Children.Clear();
            displayed = 0;
            var snapshot = inventory.Snapshot;
            if (snapshot is null) return;
            if (picker.SelectedIndex == 0)
            {
                headers = ["Equipment manufacturer", "Part number", "Description", "Bin", "On hand", "Reorder level", "Status", "Part link"];
                var makers = snapshot.Equipment.ToDictionary(item => item.Id, item => item.Make);
                var fitments = snapshot.Fitments.ToLookup(item => item.PartId, item => item.EquipmentId);
                rows = snapshot.Parts.Where(part => part.IsConsumable).SelectMany(part =>
                    fitments[part.Id].Select(id => makers.GetValueOrDefault(id)).Where(make => !string.IsNullOrWhiteSpace(make))
                    .Distinct(StringComparer.OrdinalIgnoreCase).DefaultIfEmpty(null).Select(make => (Make: make, Part: part)))
                    .OrderBy(item => item.Make is null).ThenBy(item => item.Make, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.Part.Number, StringComparer.OrdinalIgnoreCase)
                    .Select(item => new[] { item.Make ?? "Unspecified", item.Part.Number, item.Part.Description,
                        item.Part.Bin, item.Part.OnHand.ToString("N0"), item.Part.ReorderLevel.ToString("N0"),
                        item.Part.OnHand <= item.Part.ReorderLevel ? "Reorder" : "", item.Part.SupplierUrl }).ToArray();
                render = row =>
                {
                    var content = Stack(4, Text(row[0], 13, Muted, true), Text(row[1] + "  " + row[2], 16, Ink, true),
                        Text($"{row[4]} on hand · Reorder level {row[5]}" + (row[6].Length > 0 ? " · Reorder" : ""), 14, Green));
                    if (Uri.TryCreate(row[7], UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    {
                        var link = SecondaryButton("Open part page");
                        link.Clicked += async (_, _) =>
                        {
                            try { await Launcher.Default.OpenAsync(uri); }
                            catch (Exception error) { await ErrorAsync(page, error); }
                        };
                        content.Children.Add(link);
                    }
                    return Card(content);
                };
            }
            else
            {
                headers = ["Recorded", "Part number", "Description", "Stock change", "Equipment"];
                rows = snapshot.History.Select(item => new[] { item.RecordedUtc.ToLocalTime().ToString("g"), item.PartNumber,
                    item.Description, item.Quantity.ToString("+#,0;-#,0;0"), item.Equipment }).ToArray();
                render = row => Card(Stack(4, Text(row[1] + "  " + row[2], 16, Ink, true),
                    Text($"{row[0]} · {row[3]} units" + (row[4].Length > 0 ? $" · {row[4]}" : ""), 14, Muted)));
            }
            print.IsEnabled = rows.Length > 0;
            if (rows.Length == 0) report.Children.Add(Text("This report has no records.", 15, Muted));
            else AddReportRows();
        };
        print.Clicked += async (_, _) =>
        {
            try
            {
                string title = picker.SelectedItem?.ToString() ?? "Inventory report";
                var html = new StringBuilder("<!doctype html><meta charset='utf-8'><style>body{font:12px sans-serif}table{width:100%;border-collapse:collapse}thead{display:table-header-group}th,td{padding:6px;border-bottom:1px solid #ccc;text-align:left;overflow-wrap:anywhere}tr{break-inside:avoid}</style>");
                html.Append("<h1>").Append(WebUtility.HtmlEncode(title)).Append("</h1><table><thead><tr>");
                foreach (var header in headers) html.Append("<th>").Append(WebUtility.HtmlEncode(header)).Append("</th>");
                html.Append("</tr></thead><tbody>");
                foreach (var row in rows)
                {
                    html.Append("<tr>");
                    foreach (var cell in row) html.Append("<td>").Append(WebUtility.HtmlEncode(cell)).Append("</td>");
                    html.Append("</tr>");
                }
                html.Append("</tbody></table>");
#if ANDROID
                AndroidReportPrinter.Print(title, html.ToString());
#else
                var path = Path.Combine(FileSystem.CacheDirectory, "inventory-report.html");
                await File.WriteAllTextAsync(path, html.ToString());
                await Share.Default.RequestAsync(new ShareFileRequest(title, new ShareFile(path)));
#endif
            }
            catch (Exception error) { await ErrorAsync(page, error); }
        };
        await Navigation.PushAsync(page);
    }
}
