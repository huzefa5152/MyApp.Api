import { useEffect, useState } from "react";
import { colors } from "../../theme";
import { getLineGoods } from "../../api/invoiceApi";

/**
 * Under an invoice line's item: the products the item holds when there is more
 * than one (a sale takes whichever product's GD comes first), and a warning
 * when the line's description reads like another item's goods (AY invoice 75:
 * V-belts billed on a conveyor-belt item). Both come from the server's name
 * rule; this only draws them.
 */
export default function LineGoodsNote({ companyId, itemTypeId, description, products }) {
  const [better, setBetter] = useState(null);
  const text = (description || "").trim();

  useEffect(() => {
    setBetter(null);
    if (!companyId || !itemTypeId || text.length < 3) return undefined;
    let live = true;
    const t = setTimeout(() => {
      getLineGoods(companyId, itemTypeId, text)
        .then(({ data }) => live && setBetter(data?.fitsItem ? null : data))
        .catch(() => {});
    }, 600);
    return () => {
      live = false;
      clearTimeout(t);
    };
  }, [companyId, itemTypeId, text]);

  if (!better && !(products?.length > 1)) return null;
  return (
    <>
      {products?.length > 1 && (
        <div style={styles.products} title="A sale takes whichever product's GD comes first">
          Holds {products.length} products: {products.join(" · ")}
        </div>
      )}
      {better && (
        <div style={styles.warn}>
          The description reads like {better.betterItemTypeName}
          {better.betterHsCode ? ` (HS ${better.betterHsCode})` : ""}, not this item. Check the
          item.
        </div>
      )}
    </>
  );
}

const styles = {
  products: { marginTop: 3, fontSize: "0.68rem", lineHeight: 1.3, color: colors.cautionInk },
  warn: {
    marginTop: 3,
    fontSize: "0.68rem",
    lineHeight: 1.3,
    color: colors.caution,
    fontWeight: 600,
  },
};
