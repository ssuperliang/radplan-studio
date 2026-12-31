import { describeArtifact } from "./build-metadata.mjs";
import { pathToFileURL } from "node:url";

/**
 * Prints the deterministic SHA-256 digest of a file or directory tree (tree digests
 * use the definition in build-metadata.mjs). Used by reproducibility checks and
 * release tooling that needs a single digest value.
 */
export async function digestPath(path) {
  const described = await describeArtifact(path);
  return described.sha256;
}

if (process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const target = process.argv[2];
  if (!target) {
    console.error("Usage: node tools/ci/digest.mjs <file-or-directory>");
    process.exitCode = 2;
  } else {
    digestPath(target)
      .then((digest) => console.log(digest))
      .catch((error) => {
        console.error(`digest: ${error.message}`);
        process.exitCode = 1;
      });
  }
}
