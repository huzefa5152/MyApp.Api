import { useId } from "react";
import { colors, formStyles } from "../../theme";
import { serialsFor, sroProblem } from "../../utils/sroReference";

/**
 * The SRO schedule and item serial of each line on a saved invoice, so a serial
 * FBR refused [0078] can be corrected without making the invoice again. FBR's
 * own values for the rate are suggested; both boxes can be typed.
 */
export default function SroReferenceFields({
  lines,
  scenario,
  rate,
  options,
  onChange,
  readOnly = false,
}) {
  const id = useId();
  return (
    <div style={styles.box}>
      <div style={styles.title}>SRO reference</div>
      <div style={styles.help}>
        FBR needs the schedule and the serial number of these goods in it, at the rate this invoice
        charges.
      </div>
      <datalist id={`${id}-schedules`}>
        {options.map((o) => (
          <option key={o.scheduleNo} value={o.scheduleNo} />
        ))}
      </datalist>
      {lines.map((line, index) => {
        const problem = readOnly
          ? ""
          : sroProblem({
              schedule: line.sroScheduleNo,
              serial: line.sroItemSerialNo,
              scenario,
              rate,
              options,
            });
        return (
          <div key={line.id || `new-${index}`} style={styles.line}>
            <div style={styles.name}>
              {index + 1}. {line.description || line.itemTypeName || "Item"}
            </div>
            <div style={styles.grid}>
              <label style={formStyles.label}>
                SRO schedule
                <input
                  type="text"
                  list={`${id}-schedules`}
                  style={styles.input}
                  value={line.sroScheduleNo || ""}
                  placeholder={scenario?.defaultSroScheduleNo || "FBR schedule"}
                  readOnly={readOnly}
                  onChange={(e) => onChange(index, { sroScheduleNo: e.target.value })}
                />
              </label>
              <label style={formStyles.label}>
                SRO item serial no.
                <input
                  type="text"
                  list={`${id}-serials-${index}`}
                  style={styles.input}
                  value={line.sroItemSerialNo || ""}
                  placeholder="serial"
                  readOnly={readOnly}
                  onChange={(e) => onChange(index, { sroItemSerialNo: e.target.value })}
                />
                <datalist id={`${id}-serials-${index}`}>
                  {serialsFor(options, line.sroScheduleNo).map((s) => (
                    <option key={s} value={s} />
                  ))}
                </datalist>
              </label>
            </div>
            {problem && <div style={styles.warn}>{problem}</div>}
          </div>
        );
      })}
    </div>
  );
}

const styles = {
  box: {
    marginTop: "0.75rem",
    padding: "0.75rem",
    border: `1px solid ${colors.cardBorder}`,
    borderRadius: 8,
  },
  title: { fontWeight: 700, fontSize: "0.85rem", color: colors.textPrimary },
  help: { fontSize: "0.78rem", color: colors.textSecondary, margin: "0.15rem 0 0.5rem" },
  line: { marginTop: "0.5rem" },
  name: { fontSize: "0.8rem", color: colors.textPrimary, marginBottom: "0.25rem" },
  grid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(220px, 100%), 1fr))",
    gap: "0.6rem",
  },
  input: { ...formStyles.input, minHeight: 44, marginTop: "0.25rem" },
  warn: { marginTop: "0.3rem", fontSize: "0.78rem", color: colors.warn },
};
