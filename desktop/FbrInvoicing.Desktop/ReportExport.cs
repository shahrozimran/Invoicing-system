using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Xml.Linq;
using Microsoft.Win32;

namespace FbrInvoicing.Desktop;

public partial class WorkspaceModuleView
{
    private WorkspaceReport? _displayed;

    private string Query()
    {
        if (Filters.Visibility != Visibility.Visible)
            return "";
        var parts = new List<string>();
        if (StartDate.SelectedDate is DateTime from)
            parts.Add($"start={from:yyyy-MM-dd}");
        if (EndDate.SelectedDate is DateTime to)
            parts.Add($"end={to:yyyy-MM-dd}");
        if (DraftLine.Clean(Hs.Text) is string hs)
            parts.Add("hs=" + Uri.EscapeDataString(hs));
        if (DraftLine.Clean(Brand.Text) is string brand)
            parts.Add("brand=" + Uri.EscapeDataString(brand));
        if (FbrStatus.SelectedIndex > 0)
            parts.Add("fbrStatus=" + Uri.EscapeDataString((string)FbrStatus.SelectedItem));
        if (Details.IsChecked == true)
            parts.Add("detailed=true");
        return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
    }

    private void Excel_Click(object sender, RoutedEventArgs e)
    {
        if (_displayed is not { } report) return;
        var save = new SaveFileDialog { Filter = "Excel workbook|*.xlsx", FileName = $"{PageTitle.Text}.xlsx" };
        if (save.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            using var file = save.OpenFile();
            WriteWorkbook(file, report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(Window.GetWindow(this), "Unable to export. Check the destination and close any open copy.");
        }
    }

    // All identifiers and user-supplied labels are inline strings, never formulas.
    internal static void WriteWorkbook(Stream file, WorkspaceReport report)
    {
        using var archive = new ZipArchive(file, ZipArchiveMode.Create, true);
        void Write(string name, XElement xml)
        {
            using var stream = archive.CreateEntry(name).Open();
            xml.Save(stream, SaveOptions.DisableFormatting);
        }
        XNamespace sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
        XElement Link(string type, string target) => new(rel + "Relationships", new XElement(rel + "Relationship",
            new XAttribute("Id", "rId1"), new XAttribute("Type", office.NamespaceName + "/" + type), new XAttribute("Target", target)));
        Write("_rels/.rels", Link("officeDocument", "xl/workbook.xml"));
        Write("xl/_rels/workbook.xml.rels", Link("worksheet", "worksheets/sheet1.xml"));
        XElement Content(string part, string type) => new(types + "Override", new XAttribute("PartName", part),
            new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml." + type + "+xml"));
        Write("[Content_Types].xml", new XElement(types + "Types",
            new XElement(types + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            Content("/xl/workbook.xml", "sheet.main"), Content("/xl/worksheets/sheet1.xml", "worksheet")));
        Write("xl/workbook.xml", new XElement(sheet + "workbook", new XAttribute(XNamespace.Xmlns + "r", office),
            new XElement(sheet + "sheets", new XElement(sheet + "sheet", new XAttribute("name", "Report"),
                new XAttribute("sheetId", 1), new XAttribute(office + "id", "rId1")))));
        XElement Cell(string value, int index)
        {
            var name = report.Columns[index].Replace(" (PKR)", "");
            if (name is "Quantity" or "Unit price" or "Discount" or "Before tax" or "GST %" or "Sales tax" or "Including tax" or "Invoices"
                && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
                return new XElement(sheet + "c", new XElement(sheet + "v", number));
            return new XElement(sheet + "c", new XAttribute("t", "inlineStr"),
                new XElement(sheet + "is", new XElement(sheet + "t", value)));
        }
        Write("xl/worksheets/sheet1.xml", new XElement(sheet + "worksheet",
            new XElement(sheet + "cols", new XElement(sheet + "col", new XAttribute("min", 1),
                new XAttribute("max", report.Columns.Length), new XAttribute("width", 22), new XAttribute("customWidth", 1))),
            new XElement(sheet + "sheetData", report.Rows.Prepend(report.Columns)
                .Select(row => new XElement(sheet + "row", row.Select(Cell))))));
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (_displayed is not { } report) return;
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        var document = new FlowDocument
        {
            PageWidth = dialog.PrintableAreaWidth, PageHeight = dialog.PrintableAreaHeight,
            PagePadding = new Thickness(26), ColumnWidth = double.PositiveInfinity, FontSize = 11
        };
        document.Blocks.Add(new Paragraph(new Bold(new Run($"{PageTitle.Text}  •  {_session?.Company?.Name}  •  PKR"))) { FontSize = 17 });
        foreach (var row in report.Rows)
        {
            var paragraph = new Paragraph { KeepTogether = true, Margin = new Thickness(0, 6, 0, 8) };
            for (int i = 0; i < row.Length; i++)
            {
                if (row[i] == "") continue;
                paragraph.Inlines.Add(new Bold(new Run(report.Columns[i] + "  ")));
                paragraph.Inlines.Add(new Run(row[i] + "     "));
            }
            document.Blocks.Add(paragraph);
        }
        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, PageTitle.Text);
    }
}
