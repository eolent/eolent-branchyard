// A text that keeps its line breaks and its fixed-width font (an error text, a log, a rendered compose file), shown the way the kit has for such a text:
// a read-only `Textarea` with `mono`. The kit does not style a plain pre element, and a screen takes its look from the parts of @eolent/ui only.
import type { ReactNode } from "react";
import { Textarea } from "@eolent/ui";

/** The longest the box grows before it scrolls, in lines. */
const maxRows = 24;

/** About how many characters fit in one line of the box; a longer line wraps, so it counts as more than one row. */
const lineWidth = 100;

export function Preformatted(props: { value: string; label?: string }): ReactNode {
  // A line that wraps takes more than one row, so the rows are counted by width too, not by line breaks alone.
  const lines = props.value.split("\n").reduce((rows, line) => rows + Math.max(1, Math.ceil(line.length / lineWidth)), 0);
  return <Textarea readOnly mono rows={Math.min(Math.max(lines, 2), maxRows)} value={props.value} aria-label={props.label} />;
}
