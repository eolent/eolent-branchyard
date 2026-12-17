import { useState } from "react";
import type { ReactNode } from "react";
import { Button, Dialog, FormField, Stack, Textarea } from "@eolent/ui";

/** The words of a `CodeBlock`, already localized (the component belongs to no module's messages, so it can move to the kit). */
export interface CodeBlockLabels {
  readonly expand: string;
  readonly copy: string;
  readonly copied: string;
  readonly done: string;
}

/**
 * A long text (a compose file, a payload) the way a chat shows a snippet: a read-only preview of its first lines on the page, and Expand opens the whole text in a large dialog,
 * where it is edited unless `onChange` is left out. Copy puts the text on the clipboard. Written to move into `@eolent/ui`.
 */
export function CodeBlock(props: {
  readonly id: string;
  readonly label: string;
  readonly title: string;
  readonly value: string;
  readonly labels: CodeBlockLabels;
  readonly onChange?: ((value: string) => void) | undefined;
  readonly previewLines?: number;
}): ReactNode {
  const [expanded, setExpanded] = useState(false);
  // The text that was copied: the label says "Copied" only while the text is still that one.
  const [copiedValue, setCopiedValue] = useState<string | undefined>(undefined);
  const copied = copiedValue === props.value;
  const preview = props.previewLines ?? 12;
  const lines = props.value.split("\n").length;
  // The clipboard API is missing in an insecure context: there the button is left out.
  const canCopy = typeof navigator !== "undefined" && navigator.clipboard !== undefined;
  const copy = (): void => {
    const value = props.value;
    navigator.clipboard.writeText(value).then(
      () => {
        setCopiedValue(value);
      },
      () => {
        setCopiedValue(undefined);
      },
    );
  };
  return (
    <Stack>
      <FormField htmlFor={props.id} label={props.label}>
        <Textarea id={props.id} mono readOnly rows={Math.min(preview, Math.max(3, lines))} value={props.value} />
      </FormField>
      <Stack direction="horizontal">
        <Button
          variant="outline"
          size="sm"
          onClick={() => {
            setExpanded(true);
          }}
        >
          {props.labels.expand}
        </Button>
        {canCopy ? (
          <Button variant="ghost" size="sm" onClick={copy}>
            {copied ? props.labels.copied : props.labels.copy}
          </Button>
        ) : null}
      </Stack>
      <Dialog
        open={expanded}
        title={props.title}
        onClose={() => {
          setExpanded(false);
        }}
      >
        <Stack>
          <Textarea
            id={`${props.id}-expanded`}
            aria-label={props.label}
            mono
            readOnly={props.onChange === undefined}
            rows={Math.min(40, Math.max(20, lines + 1))}
            value={props.value}
            onChange={(event) => {
              props.onChange?.(event.target.value);
            }}
          />
          <Stack direction="horizontal">
            <Button
              onClick={() => {
                setExpanded(false);
              }}
            >
              {props.labels.done}
            </Button>
          </Stack>
        </Stack>
      </Dialog>
    </Stack>
  );
}
