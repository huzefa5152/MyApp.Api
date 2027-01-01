// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import BilledChallanEditForm from "./BilledChallanEditForm";
import { getBilledChallanEdit, updateBilledChallanEdit } from "../api/challanApi";
const { permissions } = vi.hoisted(() => ({ permissions: new Set() }));
vi.mock("../contexts/PermissionsContext", () => ({
  usePermissions: () => ({ has: (k) => permissions.has(k) }),
}));
vi.mock("../api/challanApi", () => ({
  getBilledChallanEdit: vi.fn(),
  updateBilledChallanEdit: vi.fn(),
}));
vi.mock("../api/unitsApi", () => ({ getAllUnits: () => Promise.resolve({ data: [] }) }));
vi.mock("./LineItemsEditor", () => ({
  default: ({ items, onItemsChange }) => (
    <div>
      <input
        aria-label="Quantity"
        value={items[0].quantity}
        onChange={(e) => onItemsChange([{ ...items[0], quantity: e.target.value }])}
      />
      <button
        type="button"
        onClick={() =>
          onItemsChange([
            ...items,
            { id: 0, description: "New item", quantity: 2, unit: "Pcs", unitPrice: 25 },
          ])
        }
      >
        Add priced item
      </button>
    </div>
  ),
}));
const challan = { id: 7, companyId: 2, challanNumber: 9 };
const data = {
  challan: {
    ...challan,
    version: "delivery-version",
    items: [
      { id: 3, description: "Goods", quantity: 2, unit: "Pcs", supplierId: 5, actualUnitCost: 9 },
    ],
  },
  billVersion: "bill-version",
  bill: {
    id: 8,
    invoiceNumber: 10,
    companyId: 2,
    clientName: "Sample buyer",
    gstRate: 18,
    grandTotal: 236,
    amountPaid: 0,
    items: [{ id: 4, deliveryItemId: 3, unitPrice: 100, lineTotal: 200 }],
  },
};
beforeEach(() => {
  vi.clearAllMocks();
  permissions.clear();
  permissions.add("challans.manage.update");
  permissions.add("bills.manage.update");
  getBilledChallanEdit.mockResolvedValue({ data: structuredClone(data) });
  updateBilledChallanEdit.mockResolvedValue({ data: {} });
});
afterEach(cleanup);
it("reviews first, then atomically sends delivery IDs, source versions and rates", async () => {
  const onSaved = vi.fn();
  render(<BilledChallanEditForm challan={challan} onSaved={onSaved} />);
  await screen.findByLabelText("Quantity");
  fireEvent.change(screen.getByLabelText("Quantity"), { target: { value: "3" } });
  fireEvent.click(screen.getByText("Add priced item"));
  fireEvent.click(screen.getByText("Review changes"));
  expect(updateBilledChallanEdit).not.toHaveBeenCalled();
  expect(screen.getByText("Review delivery changes")).toBeTruthy();
  fireEvent.click(screen.getByText("Save challan & update bill"));
  await screen.findByText("Challan and bill saved");
  expect(updateBilledChallanEdit).toHaveBeenCalledWith(7, {
    version: "delivery-version",
    billVersion: "bill-version",
    items: [
      {
        id: 3,
        itemTypeId: null,
        salesOrderItemId: null,
        description: "Goods",
        quantity: 3,
        unit: "Pcs",
        billUnitPrice: 100,
        supplierId: 5,
        actualUnitCost: 9,
      },
      {
        id: 0,
        itemTypeId: null,
        salesOrderItemId: null,
        description: "New item",
        quantity: 2,
        unit: "Pcs",
        billUnitPrice: 25,
        supplierId: null,
        actualUnitCost: null,
      },
    ],
  });
  fireEvent.click(screen.getByText("Done"));
  expect(onSaved).toHaveBeenCalledOnce();
});
it("does not fetch or save without both permissions", () => {
  permissions.delete("bills.manage.update");
  render(<BilledChallanEditForm challan={challan} />);
  expect(screen.getByRole("alert")).toBeTruthy();
  expect(getBilledChallanEdit).not.toHaveBeenCalled();
  expect(screen.queryByText("Review changes")).toBeNull();
});
it("blocks reductions below allocated receipts", async () => {
  getBilledChallanEdit.mockResolvedValue({
    data: { ...data, bill: { ...data.bill, amountPaid: 200 } },
  });
  render(<BilledChallanEditForm challan={challan} />);
  await screen.findByLabelText("Quantity");
  fireEvent.change(screen.getByLabelText("Quantity"), { target: { value: 1 } });
  expect(screen.getByRole("button", { name: "Review changes" }).disabled).toBe(true);
  expect(updateBilledChallanEdit).not.toHaveBeenCalled();
});
it("shows server refusal without claiming a save or closing", async () => {
  updateBilledChallanEdit.mockRejectedValue({
    response: { data: { error: "Bill changed. Reload." } },
  });
  const onSaved = vi.fn();
  render(<BilledChallanEditForm challan={challan} onSaved={onSaved} />);
  await screen.findByLabelText("Quantity");
  fireEvent.change(screen.getByLabelText("Quantity"), { target: { value: "3" } });
  fireEvent.click(screen.getByText("Review changes"));
  fireEvent.click(screen.getByText("Save challan & update bill"));
  await waitFor(() => expect(screen.getByRole("alert").textContent).toContain("Bill changed"));
  expect(onSaved).not.toHaveBeenCalled();
  expect(screen.queryByText("Challan and bill saved")).toBeNull();
});

it("does not offer a save when FBR locked the delivery during loading", async () => {
  getBilledChallanEdit.mockRejectedValue({
    response: { data: { error: "FBR submission has started." } },
  });
  render(<BilledChallanEditForm challan={challan} />);
  await waitFor(() => expect(screen.getByRole("alert").textContent).toContain("FBR submission"));
  expect(screen.queryByText("Review changes")).toBeNull();
  expect(updateBilledChallanEdit).not.toHaveBeenCalled();
});
it("shows soft stock warnings after a successful save", async () => {
  updateBilledChallanEdit.mockResolvedValue({
    data: { stockWarnings: [{ itemTypeId: 7, itemTypeName: "Sample stock", onHand: -1 }] },
  });
  render(<BilledChallanEditForm challan={challan} />);
  await screen.findByLabelText("Quantity");
  expect(screen.getByRole("button", { name: "Review changes" }).disabled).toBe(true);
  fireEvent.change(screen.getByLabelText("Quantity"), { target: { value: "3" } });
  fireEvent.click(screen.getByText("Review changes"));
  fireEvent.click(screen.getByText("Save challan & update bill"));
  await screen.findByText("Challan and bill saved");
  expect(screen.getByRole("alert").textContent).toContain("on-hand is -1");
});
it("saves a PO that arrived after billing, on its own", async () => {
  render(<BilledChallanEditForm challan={challan} />);
  await screen.findByLabelText("Quantity");
  expect(screen.getByLabelText("PO Date").disabled).toBe(true);
  fireEvent.change(screen.getByLabelText(/PO Number/), { target: { value: " 4700128550 " } });
  fireEvent.change(screen.getByLabelText("PO Date"), { target: { value: "2026-12-23" } });
  fireEvent.click(screen.getByText("Review changes"));
  expect(screen.getByText(/None → 4700128550 \(2026-12-23\)/)).toBeTruthy();
  fireEvent.click(screen.getByText("Save challan & update bill"));
  await screen.findByText("Challan and bill saved");
  expect(updateBilledChallanEdit.mock.calls[0][1]).toMatchObject({
    poNumber: "4700128550",
    poDate: "2026-12-23",
  });
});
