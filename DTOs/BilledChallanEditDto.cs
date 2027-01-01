namespace MyApp.Api.DTOs;

public class BilledChallanEditDto
{
    public string Version { get; set; } = "";
    public string BillVersion { get; set; } = "";
    public List<DeliveryItemDto> Items { get; set; } = new();
    /// <summary>Null leaves PO number AND date as they are; blank clears both.</summary>
    [System.ComponentModel.DataAnnotations.MaxLength(100)]
    public string? PoNumber { get; set; }
    public DateTime? PoDate { get; set; }
}

public class BilledChallanEditContextDto
{
    public DeliveryChallanDto Challan { get; set; } = null!;
    public InvoiceDto Bill { get; set; } = null!;
    public string BillVersion { get; set; } = "";
}
