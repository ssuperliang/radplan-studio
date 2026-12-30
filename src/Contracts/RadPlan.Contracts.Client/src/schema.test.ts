import { readFile } from "node:fs/promises";
import openapiTS, { astToString } from "openapi-typescript";
import { describe, expect, it } from "vitest";

describe("generated schema", () => {
  it("matches what openapi-typescript produces from the committed v1 spec", async () => {
    const specUrl = new URL("../../openapi/radplan-api-v1.json", import.meta.url);
    const schemaUrl = new URL("./schema.d.ts", import.meta.url);

    const ast = await openapiTS(specUrl);
    const regenerated = astToString(ast);
    // The CLI prepends the auto-generated header comment; the programmatic API does not.
    const committed = (await readFile(schemaUrl, "utf8")).replace(/^\/\*\*[\s\S]*?\*\/\s*/, "");

    expect(committed).toBe(regenerated);
  });
});
