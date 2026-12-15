using System.Globalization;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace InvoiceValidation.Api;

internal static class DemoInvoice
{
    private static readonly string[] Suppliers =
    [
        "North Harbour Systems", "Blue Cedar Studio", "Atlas Office Supply", "Linden Logistics",
        "Riverbend Print", "Westgate Consulting", "Quartz Analytics", "Maple Leaf Design",
        "Springfield Networks", "Orchard Digital", "Granite Support", "Bright Labs"
    ];
    private static readonly string[] Services =
        ["Server maintenance", "Design review", "Office supplies", "Parcel delivery",
         "Print production", "Consulting", "Data analysis", "Layout design",
         "Network support", "Website hosting", "Technical support", "Software testing"];
    private static readonly string[] Currencies = ["UAH", "EUR", "USD", "GBP"];

    public static InvoiceData Create(int i)
    {
        int vendor = i % Suppliers.Length;
        var date = new DateOnly(2026, 1, 4).AddDays(7 * i);
        var currency = Currencies[(vendor + i / Suppliers.Length) % Currencies.Length];
        decimal quantity = 1 + i * 3 % 8;
        decimal price = (42.50m + i * 7.25m) * (currency == "UAH" ? 40 : 1);
        decimal net = quantity * price;
        decimal tax = net * .20m;
        // Intentional errors let the operator demonstrate MR-08 and manual correction.
        decimal gross = net + tax + (i % 5 == 0 ? 10 : 0);
        return new InvoiceData
        {
            InvoiceNumber = $"DEMO-2026-{i:000}", InvoiceDate = date, Currency = currency,
            DocumentType = DocumentType.Invoice, SupplierName = Suppliers[vendor], BuyerName = "Demo Office",
            ServiceFrom = date.AddDays(-1), ServiceTo = date,
            LinesComplete = true, TaxGroupsComplete = true, AllocationComplete = true, AdjustmentsComplete = true,
            Lines = [new(1) { Description = Services[vendor], Quantity = quantity, Price = price,
                PriceBaseQty = 1, Net = net, Tax = tax, TaxCategory = "S", TaxRate = new(.20m), Charge = 0, Allowance = 0 }],
            TaxGroups = [new() { Category = "S", Rate = new(.20m), TaxableBase = net, Tax = tax,
                AllocatedAllowance = 0, AllocatedCharge = 0 }],
            Net = net, Tax = tax, Gross = gross, Payable = gross, Prepaid = 0, Rounding = 0, Charge = 0, Allowance = 0
        };
    }

    public static byte[] Pdf(InvoiceData data)
    {
        var doc = new PdfDocumentBuilder();
        var page = doc.AddPage(595, 842);
        var regular = doc.AddStandard14Font(Standard14Font.Helvetica);
        var bold = doc.AddStandard14Font(Standard14Font.HelveticaBold);
        void Text(string value, int x, int y, int size = 12, bool strong = false) =>
            page.AddText(value, size, new PdfPoint(x,y), strong ? bold : regular);
        void Rule(int y) => page.DrawLine(new PdfPoint(44,y), new PdfPoint(550,y), .8);
        static string Money(decimal? value) => value!.Value.ToString("N2", CultureInfo.InvariantCulture);
        var line = data.Lines.Single();
        Text("INVOICE",44,760,30,true);
        Text(data.InvoiceNumber!,370,765,16,true);
        Rule(731);
        Text("Supplier",44,686,11,true);
        Text(data.SupplierName!,44,660,17,true);
        Text("Bill to",370,686,11,true);
        Text(data.BuyerName!,370,660,15);
        Text($"Service period: {data.ServiceFrom:yyyy-MM-dd} - {data.ServiceTo:yyyy-MM-dd}",44,609);
        Text($"Invoice date: {data.InvoiceDate:yyyy-MM-dd}",370,609);
        Rule(550);
        Text("Description",44,519,12,true);
        Text("Qty",260,519,12,true);
        Text("Unit price",330,519,12,true);
        Text("Net amount",460,519,12,true);
        Text(line.Description!,44,478);
        Text(line.Quantity.ToString()!,260,478);
        Text(Money(line.Price),330,478);
        Text(Money(data.Net),460,478);
        Rule(446);
        Text("Currency: " + data.Currency,44,395);
        Text("Subtotal",330,395); Text(Money(data.Net),460,395);
        Text("VAT 20%",330,359); Text(Money(data.Tax),460,359);
        Rule(324);
        Text("Amount due",44,273,17,true);
        Text(data.Currency + " " + Money(data.Gross),330,273,18,true);
        Rule(116);
        Text("SYNTHETIC DEMO DOCUMENT   /   NOT FOR PAYMENT",44,83,11,true);
        return doc.Build();
    }
}
