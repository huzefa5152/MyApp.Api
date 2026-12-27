/**
 * The further tax rate on a bill. What is typed here is what the bill charges
 * and what FBR is sent, 0 included. Styles come from the form it sits in.
 */
export default function FurtherTaxField({ value, onChange, styles, readOnly = false }) {
  return (
    <div style={{ flex: 1, minWidth: 140 }}>
      <label style={styles.label} htmlFor="further-tax-rate">
        Further Tax (%)
      </label>
      <input
        id="further-tax-rate"
        type="number"
        min={0}
        max={100}
        step={0.01}
        style={{ ...styles.input, ...(readOnly ? styles.readOnlyInput : {}) }}
        value={value}
        onChange={(e) => onChange(e.target.value)}
        readOnly={readOnly}
        placeholder="0"
        title="Charged on the value before sales tax, added to the total and sent to FBR exactly as entered. 0 means none."
      />
    </div>
  );
}
