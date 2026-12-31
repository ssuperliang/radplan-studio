import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import {
  createDetachedFileSignature,
  resolveSigningKey,
  validateDetachedSignatureRecord,
  verifyDetachedFileSignature,
} from "./release-signing.mjs";

/**
 * Detached release-file signature hook (T1.4.3).
 *
 *   node deployment/release/sign-file.mjs sign <file> --signing-key <pem|path> --public-key-id <id> [--output <file.sig.json>]
 *   node deployment/release/sign-file.mjs verify <file> <file.sig.json> --trusted-keys <dir>
 *
 * Signing fails closed when key material is missing or invalid; verification fails closed on
 * tampered content, unknown keys or malformed signature records.
 */
export function runCli(argv) {
  const command = argv[0];
  const positional = [];
  const options = {};
  for (let index = 1; index < argv.length; index += 1) {
    const argument = argv[index];
    if (argument.startsWith("--")) {
      const value = argv[index + 1];
      if (value === undefined || value.startsWith("--")) throw new Error(`Missing value for ${argument}`);
      options[argument.slice(2)] = value;
      index += 1;
    } else {
      positional.push(argument);
    }
  }

  if (command === "sign") {
    const [target] = positional;
    if (!target) throw new Error("Usage: sign-file.mjs sign <file> --signing-key <pem|path> --public-key-id <id> [--output <file.sig.json>]");
    const publicKeyId = options["public-key-id"] ?? process.env.RADPLAN_RELEASE_PUBLIC_KEY_ID;
    const signingKey = resolveSigningKey({ signingKey: options["signing-key"], signingKeyFile: options["signing-key-file"] });
    if (!signingKey) throw new Error("No signing key configured; pass --signing-key or set RADPLAN_RELEASE_SIGNING_KEY.");
    if (!publicKeyId) throw new Error("No public key id configured; pass --public-key-id or set RADPLAN_RELEASE_PUBLIC_KEY_ID.");
    const targetPath = resolve(target);
    const record = createDetachedFileSignature(targetPath, { signingKey, publicKeyId });
    validateDetachedSignatureRecord(record);
    const output = resolve(options.output ?? `${targetPath}.sig.json`);
    mkdirSync(dirname(output), { recursive: true });
    writeFileSync(output, `${JSON.stringify(record, null, 2)}\n`, "utf8");
    console.log(`Signed ${record.target.fileName} (${record.target.sha256}) with key ${record.publicKeyId}: ${output}`);
    return { record, output };
  }

  if (command === "verify") {
    const [target, signatureFile] = positional;
    if (!target || !signatureFile) throw new Error("Usage: sign-file.mjs verify <file> <file.sig.json> --trusted-keys <dir>");
    const trustedKeys = options["trusted-keys"] ?? process.env.RADPLAN_RELEASE_TRUSTED_KEYS;
    if (!trustedKeys) throw new Error("A trusted key store is required; pass --trusted-keys or set RADPLAN_RELEASE_TRUSTED_KEYS.");
    if (!existsSync(signatureFile)) throw new Error(`Signature file not found: ${signatureFile}`);
    const record = JSON.parse(readFileSync(signatureFile, "utf8"));
    const result = verifyDetachedFileSignature(resolve(target), record, resolve(trustedKeys));
    console.log(`Verified detached signature for ${result.fileName} (key ${result.publicKeyId}).`);
    return result;
  }

  throw new Error("Usage: sign-file.mjs <sign|verify> ...");
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  try {
    runCli(process.argv.slice(2));
  } catch (error) {
    console.error(`sign-file: ${error.message}`);
    process.exitCode = 1;
  }
}
