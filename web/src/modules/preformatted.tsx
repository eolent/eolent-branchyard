// A text that keeps its line breaks and its fixed-width font (an error text, a log, a rendered compose file), shown the way the kit has for such a text:
// a read-only `Textarea` with `mono`. The kit does not style a plain `<pre>`, and a screen takes its look from the parts of @eolent/ui only.
import type { ReactNode } from "react";
import { Textarea } from "@eolent/ui";

/** The longest the box grows before it scrolls, in lines. */
const maxRows = 24;

export function Preformatted(props: { value: string; label?: string }): ReactNode {
  const lines = props.value.split("\n").length;
  return <Textarea readOnly mono rows={Math.min(Math.max(lines, 2), maxRows)} value={props.value} aria-label={props.label} />;
}
