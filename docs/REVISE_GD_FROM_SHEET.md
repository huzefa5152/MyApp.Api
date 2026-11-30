# Revise a GD from a sheet

Use this when a GD that is already in the software has changed: customs
re-assessed it, quantities or values were corrected, lines were added or
dropped. You upload the whole GD as it should now read, check the plan, and
apply it in one go.

It works on a GD whose goods arrived (mode **New Arrivals**). You need the
Import Costing permission to run it.

## Before you start

- Have the revised sheet ready as an Excel file. It must carry the **same GD
  number** on every row.
- The sheet is the **whole** GD. A line that is not on the sheet is removed
  from the GD.
- If the GD has charges spread over its lines, remove the charges first and
  add them again afterwards.

## Steps

1. Open **Purchases > Consignments**.
2. In **Company**, choose the company the GD belongs to.
3. Find the GD in the list. On its row, press the blue sheet button
   (**Revise from a sheet**).
4. Choose where your figures come from:
   - **You already have the revised sheet** (for example from your
     consultant): go to step 5.
   - **You want to edit the recorded GD**: press **Download this GD as a
     sheet**, open it in Excel, change the figures, add rows for new lines,
     delete rows the GD no longer has, save and close the file.
5. Press **Upload the revised sheet** and choose the file. Close the file in
   Excel first, or it cannot be read.
6. Read the plan. Nothing has changed yet.
   - The boxes at the top count the lines: **Changed**, **New**, **Removed**,
     **Unchanged**, and the landed cost now and after the revision.
   - Each line below shows the old figure struck through and the new one
     beside it.
   - **Grey notes** are for your information: a column read from a different
     position, a totals row that was skipped, rows for another GD that were
     ignored.
   - **Red messages** stop the revision. Each one says what to correct in the
     sheet. Correct it and upload again.
7. Check three things before you apply:
   - **After the revision** equals the total landed cost on your sheet.
   - Every **Removed** line is one you really mean to drop. A line you only
     renamed can show as one Removed and one New; if that is wrong, put the
     old description back on the sheet and upload again.
   - Each **New** line shows the item it will join (`item: ...`). A new line
     with no item named creates a new item.
8. Type the reason in **Why** (for example "GD revised by customs"). It is
   kept in the history.
9. Press **Revise the GD**. The dialog closes and the list shows the GD with
   its new line count and total cost.

## When the revised quantity is less than what was already sold

In a company valued FIFO by GD the revision still applies. The plan shows a
note for each such item, for example:

> "ITEM NAME": this GD brought in 320 and the revised sheet brings 189, but
> only 0.0007 is still held. Its stock will show -130.9993 until more of it
> arrives.

The item then shows a negative balance, the same as when goods are invoiced
before their GD arrives. The next GD or stock entry for that item settles it.

The figure in the note is worked out before the revision. Invoices that take
their **amount** out of stock are re-priced at the GD's new cost when the
revision is applied, so the balance you see afterwards can differ a little
from the note. Check the item on the stock screen after you apply.

A company on the weighted average that refuses sales beyond stock refuses such
a revision too: the message is red and names the item.

## After you apply

- **Consignments** shows the GD's new total cost and line count; expand the
  row to see the lines.
- The GD's journal entry is re-posted with the new figures.
- The stock screens show the new quantities, including any negative balance.
- Invoices already filed are not changed.

## If something is wrong afterwards

Revise again: upload a corrected sheet for the same GD. Uploading the sheet
that matches the GD changes nothing and says so.
