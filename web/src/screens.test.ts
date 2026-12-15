// The screens take their look from the parts of @eolent/ui. scripts/check-screens.mjs (the kit's template, run by `npm test`) refuses plain lists, tables and style or class attributes;
// it does not look for a plain <pre>, so this test does: a text that keeps its line breaks is `Preformatted`.
import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";

const modules = join(import.meta.dirname, "modules");

describe("the screens", () => {
  it("draw no plain <pre>", () => {
    const offenders = readdirSync(modules, { recursive: true, encoding: "utf8" })
      .filter((name) => /\.tsx$/.test(name) && !/\.test\.tsx$/.test(name))
      .filter((name) => /<pre[\s>]/.test(readFileSync(join(modules, name), "utf8")));
    expect(offenders).toEqual([]);
  });
});
