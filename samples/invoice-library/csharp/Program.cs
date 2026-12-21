using Agni.Runtime;
using Invoicing;

var lines = new AgniList<invoice.LineItem>(3)
    .Add(new invoice.LineItem("notebook", 3, 450))
    .Add(new invoice.LineItem("pen", 10, 125))
    .Add(new invoice.LineItem("stapler", 1, 1899));

var order = new invoice.Invoice(lines, new invoice.Discount.PercentOff(10), 825);
invoice.Totals sums = invoice.totals(order);
Console.WriteLine($"subtotal {sums.subtotal}, discount {sums.discount}, tax {sums.tax}, total {sums.total}");

AgniList<long> parts = invoice.instalments(sums.total, 3);
long paid = 0;
for (int i = 0; i < parts.Length; i++)
{
    paid += parts.ItemAt(i);
}
Console.WriteLine($"in 3 instalments: {parts}, adding up to {paid}");
