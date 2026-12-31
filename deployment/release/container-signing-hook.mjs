import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import {
  resolveSigningKey,
  signContainerImage,
  validateContainerSignatureRecord,
  verifyContainerImageSignature,
} from "./release-signing.mjs";

/**
 * Container image signing hook (T1.4.3).
 *
 * Production OCI image signing keys and registry credentials live only in the release
 * environment; this hook fails closed when they are absent and never registers or pushes
 * images itself. It produces a detached signature record over the immutable image digest.
 *
 *   node deployment/release/container-signing-hook.mjs sign --image <ref> --digest sha256:<hex> \
 *     --signing-key <pem|path> --public-key-id <id> --output <file.json>
 *   node deployment/release/container-signing-hook.mjs verify <signature.json> --trusted-keys <dir>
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
    const imageReference = options.image;
    const imageDigest = options.digest;
    if (!imageReference) throw new Error("Missing --image <repository:tag>; container signing requires an immutable image reference.");
    if (!imageDigest) {
      throw new Error("Missing --digest sha256:<64 hex>; pushing/building an image and resolving its digest remains a release-agent step.");
    }
    const signingKey = resolveSigningKey({
      signingKey: options["signing-key"],
      signingKeyFile: options["signing-key-file"],
    });
    if (!signingKey) {
      throw new Error(
        "Container image signing requires injected release credentials (--signing-key or RADPLAN_RELEASE_SIGNING_KEY); no keys are stored in the repository.",
      );
    }
    const publicKeyId = options["public-key-id"] ?? process.env.RADPLAN_RELEASE_PUBLIC_KEY_ID;
    if (!publicKeyId) throw new Error("Missing --public-key-id (or RADPLAN_RELEASE_PUBLIC_KEY_ID).");
    const record = signContainerImage({ imageReference, imageDigest, signingKey, publicKeyId, signedAt: options["signed-at"] });
    validateContainerSignatureRecord(record);
    if (!options.output) throw new Error("Missing --output <signature.json>");
    const output = resolve(options.output);
    mkdirSync(dirname(output), { recursive: true });
    writeFileSync(output, `${JSON.stringify(record, null, 2)}\n`, "utf8");
    console.log(`Signed container image ${record.image.reference}@${record.image.digest} with key ${record.publicKeyId}: ${output}`);
    return record;
  }

  if (command === "verify") {
    const [signatureFile] = positional;
    if (!signatureFile) throw new Error("Usage: container-signing-hook.mjs verify <signature.json> --trusted-keys <dir>");
    const trustedKeys = options["trusted-keys"] ?? process.env.RADPLAN_RELEASE_TRUSTED_KEYS;
    if (!trustedKeys) throw new Error("A trusted key store is required; pass --trusted-keys or set RADPLAN_RELEASE_TRUSTED_KEYS.");
    if (!existsSync(signatureFile)) throw new Error(`Signature file not found: ${signatureFile}`);
    const record = JSON.parse(readFileSync(signatureFile, "utf8"));
    const result = verifyContainerImageSignature(record, resolve(trustedKeys));
    console.log(
      `Verified container image signature for ${result.imageReference}@${result.imageDigest} (key ${result.publicKeyId}).`,
    );
    return result;
  }

  throw new Error("Usage: container-signing-hook.mjs <sign|verify> ...");
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  try {
    runCli(process.argv.slice(2));
  } catch (error) {
    console.error(`container-signing-hook: ${error.message}`);
    process.exitCode = 1;
  }
}
