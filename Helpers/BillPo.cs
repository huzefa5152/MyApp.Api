using MyApp.Api.Models;

namespace MyApp.Api.Helpers;

/// <summary>
/// The customer PO of a bill made from delivery challans. The challans hold it and
/// the bill reads it from them. A bill whose PO was typed while billing also has a
/// copy of its own, which wins on the prints, so every later change goes through here.
/// </summary>
public static class BillPo
{
    /// <summary>The bill's challans do not all carry the same PO number (a blank one counts).</summary>
    public static bool Varies(Invoice bill) =>
        bill.DeliveryChallans.Select(c => (c.PoNumber ?? "").Trim()).Distinct().Count() > 1;

    /// <summary>Set one PO on every challan of the bill, and on the bill's own copy.</summary>
    public static void SetOnAll(Invoice bill, string? poNumber, DateTime? poDate)
    {
        var po = (poNumber ?? "").Trim();
        foreach (var challan in bill.DeliveryChallans)
        {
            challan.PoNumber = po;
            challan.PoDate = po.Length == 0 ? null : poDate?.Date;
        }
        Sync(bill);
    }

    /// <summary>
    /// Bring the bill's own copy back in step after its challans changed. Challans with
    /// different POs leave it empty, so the bill lists them all.
    /// </summary>
    public static void Sync(Invoice bill)
    {
        var numbers = bill.DeliveryChallans.Select(c => (c.PoNumber ?? "").Trim())
            .Where(p => p.Length > 0).Distinct().ToList();
        var dates = bill.DeliveryChallans.Where(c => c.PoDate.HasValue).Select(c => c.PoDate).Distinct().ToList();
        if (!string.IsNullOrWhiteSpace(bill.PoNumber)) bill.PoNumber = numbers.Count == 1 ? numbers[0] : null;
        if (bill.PoDate.HasValue) bill.PoDate = dates.Count == 1 ? dates[0] : null;
    }
}
