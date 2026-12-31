import { createHash } from "node:crypto";
import { mkdirSync, readFileSync, renameSync, writeFileSync } from "node:fs";
import { join, resolve } from "node:path";
import { pathToFileURL } from "node:url";

/**
 * Offline CycloneDX 1.5 SBOM generation (T1.4.3) for the RadPlan Studio release bundle:
 *   - `sbom-nuget.cdx.json`     NuGet packages (from `dotnet list package --format json`)
 *   - `sbom-npm.cdx.json`       npm packages (from pnpm-lock.yaml)
 *   - `sbom-container.cdx.json` server container image (component + base image + NuGet packages)
 *
 * No external services or registry calls are needed. Output is deterministic for the same
 * inputs/timestamp: components are sorted, the serial number is derived from the content and
 * project paths/credentials are never copied into the SBOM.
 */
export const SBOM_SCHEMA_VERSION = 1;
export const SBOM_SPEC_VERSION = "1.5";
export const SBOM_TOOL = { vendor: "RadPlan Studio", name: "radplan-sbom-generator", version: "1.0.0" };
export const SBOM_FILES = {
  nuget: "sbom-nuget.cdx.json",
  npm: "sbom-npm.cdx.json",
  container: "sbom-container.cdx.json",
};
const BASE_IMAGE = "mcr.microsoft.com/dotnet/aspnet:10.0";

function hashAlgorithmName(algorithm) {
  const names = { sha1: "SHA-1", sha256: "SHA-256", sha384: "SHA-384", sha512: "SHA-512" };
  return names[algorithm.toLowerCase()] ?? null;
}

function compareText(left, right) {
  return left < right ? -1 : left > right ? 1 : 0;
}

function parsePnpmPackageKey(key, lineNumber) {
  const trimmed = key.trim();
  let separator = trimmed.lastIndexOf("@");
  if (separator <= 0) throw new Error(`Invalid pnpm lockfile package key at line ${lineNumber}: ${key}`);
  const name = trimmed.slice(0, separator);
  const version = trimmed.slice(separator + 1);
  if (!name || !version || /\s/.test(version) || version.includes("(")) {
    throw new Error(`Invalid pnpm lockfile package key at line ${lineNumber}: ${key}`);
  }
  return { name, version };
}

/** Parses pnpm-lock.yaml (v9 layout) package entries. Returns sorted `{name, version, integrity?}`. */
export function parsePnpmLock(lockContent) {
  if (typeof lockContent !== "string" || !/^lockfileVersion:\s*['"]?\d+/m.test(lockContent)) {
    throw new Error("Invalid pnpm lockfile: missing lockfileVersion");
  }
  const lines = lockContent.split(/\r?\n/);
  let inPackages = false;
  let sawPackagesSection = false;
  let current = null;
  const byKey = new Map();

  for (const [index, line] of lines.entries()) {
    if (/^packages:\s*$/.test(line)) {
      inPackages = true;
      sawPackagesSection = true;
      current = null;
      continue;
    }
    if (/^\S/.test(line)) {
      inPackages = false;
      current = null;
      continue;
    }
    if (!inPackages) continue;

    const entryMatch = line.match(/^  (?! )('([^']+)'|"([^"]+)"|([^:\s'"]+)):\s*$/);
    if (entryMatch) {
      const key = entryMatch[2] ?? entryMatch[3] ?? entryMatch[4];
      const { name, version } = parsePnpmPackageKey(key, index + 1);
      current = { name, version, integrity: null };
      const mapKey = `${name}@${version}`;
      if (!byKey.has(mapKey)) byKey.set(mapKey, current);
      else current = byKey.get(mapKey);
      continue;
    }

    if (current) {
      const integrityMatch = line.match(/integrity:\s*(sha(?:1|256|384|512))-([A-Za-z0-9+/=]+)/i);
      if (integrityMatch && !current.integrity) {
        current.integrity = { algorithm: integrityMatch[1], base64: integrityMatch[2] };
      }
    }
  }

  if (!sawPackagesSection) throw new Error("Invalid pnpm lockfile: missing packages section");
  if (byKey.size === 0) throw new Error("Invalid pnpm lockfile: packages section contains no package entries");
  return [...byKey.values()].sort((left, right) => {
    const nameOrder = compareText(left.name, right.name);
    return nameOrder !== 0 ? nameOrder : compareText(left.version, right.version);
  });
}

/** Parses `dotnet list <solution> package --include-transitive --format json` output. */
export function parseNugetPackageList(packageList) {
  const parsed = typeof packageList === "string" ? JSON.parse(packageList) : packageList;
  if (!parsed || typeof parsed !== "object" || Array.isArray(parsed) || !Array.isArray(parsed.projects)) {
    throw new Error("Invalid NuGet package list: expected a JSON object with a projects array");
  }

  const byKey = new Map();
  for (const project of parsed.projects) {
    if (!project || typeof project !== "object" || !Array.isArray(project.frameworks)) {
      throw new Error("Invalid NuGet package list: each project must have a frameworks array");
    }
    for (const framework of project.frameworks) {
      for (const group of ["topLevelPackages", "transitivePackages"]) {
        const packages = framework?.[group];
        if (packages === undefined) continue;
        if (!Array.isArray(packages)) {
          throw new Error(`Invalid NuGet package list: ${group} must be an array`);
        }
        for (const pkg of packages) {
          if (!pkg || typeof pkg.id !== "string" || !pkg.id || typeof pkg.resolvedVersion !== "string" || !pkg.resolvedVersion) {
            throw new Error("Invalid NuGet package list: package entries require id and resolvedVersion");
          }
          const key = `${pkg.id}@${pkg.resolvedVersion}`;
          if (!byKey.has(key)) byKey.set(key, { name: pkg.id, version: pkg.resolvedVersion });
        }
      }
    }
  }

  return [...byKey.values()].sort((left, right) => {
    const nameOrder = compareText(left.name, right.name);
    return nameOrder !== 0 ? nameOrder : compareText(left.version, right.version);
  });
}

function toNugetComponent(pkg) {
  const purl = `pkg:nuget/${encodeURIComponent(pkg.name)}@${encodeURIComponent(pkg.version)}`;
  return {
    type: "library",
    "bom-ref": purl,
    name: pkg.name,
    version: pkg.version,
    purl,
  };
}

function toNpmComponent(pkg) {
  const encodedName = pkg.name.startsWith("@")
    ? `%40${encodeURIComponent(pkg.name.slice(1)).replace(/%2F/gi, "/")}`
    : encodeURIComponent(pkg.name);
  const purl = `pkg:npm/${encodedName}@${encodeURIComponent(pkg.version)}`;
  const component = {
    type: "library",
    "bom-ref": purl,
    name: pkg.name,
    version: pkg.version,
    purl,
  };
  if (pkg.integrity) {
    const algorithm = hashAlgorithmName(pkg.integrity.algorithm);
    if (algorithm) {
      component.hashes = [
        { alg: algorithm, content: Buffer.from(pkg.integrity.base64, "base64").toString("hex") },
      ];
    }
  }
  return component;
}

function deterministicSerial(kind, rootComponent, components) {
  const seed = [
    kind,
    rootComponent.type,
    rootComponent.name,
    rootComponent.version ?? "",
    ...components.map((component) => component.purl ?? component.name),
  ].join("\n");
  const hex = createHash("sha256").update(seed).digest("hex");
  const variant = ((parseInt(hex.slice(16, 17), 16) & 0x3) | 0x8).toString(16);
  return `urn:uuid:${hex.slice(0, 8)}-${hex.slice(8, 12)}-4${hex.slice(13, 16)}-${variant}${hex.slice(17, 20)}-${hex.slice(20, 32)}`;
}

/** Builds a CycloneDX 1.5 document with deterministic ordering and serial number. */
export function buildCycloneDx({ kind, rootComponent, components, generatedAt = new Date().toISOString(), properties = [] }) {
  if (!kind) throw new Error("SBOM kind is required");
  if (!rootComponent || !rootComponent.name || !rootComponent.type) {
    throw new Error("SBOM root component requires type and name");
  }
  if (!Array.isArray(components)) throw new Error("SBOM components must be an array");
  if (Number.isNaN(Date.parse(generatedAt))) throw new Error("SBOM generatedAt must be an ISO-8601 timestamp");

  const sorted = [...components].sort((left, right) => {
    const purlOrder = compareText(left.purl ?? "", right.purl ?? "");
    return purlOrder !== 0 ? purlOrder : compareText(left.name ?? "", right.name ?? "");
  });
  const seen = new Set();
  for (const component of sorted) {
    if (!component?.type || !component?.name || !component?.version) {
      throw new Error("SBOM components require type, name and version");
    }
    if (seen.has(component.purl)) throw new Error(`SBOM contains duplicate component ${component.purl}`);
    seen.add(component.purl);
  }

  return {
    bomFormat: "CycloneDX",
    specVersion: SBOM_SPEC_VERSION,
    serialNumber: deterministicSerial(kind, rootComponent, sorted),
    version: 1,
    metadata: {
      timestamp: new Date(generatedAt).toISOString(),
      tools: [SBOM_TOOL],
      component: rootComponent,
      ...(properties.length > 0 ? { properties } : {}),
    },
    components: sorted,
  };
}

/** Generates the three SBOM documents for the release bundle. */
export function buildSbomBundle({ version, generatedAt, pnpmLockContent, nugetPackageList, containerImage }) {
  if (typeof version !== "string" || version.trim().length === 0) throw new Error("SBOM generation requires a version");
  const nugetPackages = parseNugetPackageList(nugetPackageList);
  const npmPackages = parsePnpmLock(pnpmLockContent);
  const nugetComponents = nugetPackages.map(toNugetComponent);
  const npmComponents = npmPackages.map(toNpmComponent);
  const rootApplication = { type: "application", name: "RadPlan Studio", version };
  const containerReference = containerImage ?? "radplan-server";

  const nuget = buildCycloneDx({
    kind: "nuget",
    rootComponent: { ...rootApplication },
    components: nugetComponents,
    generatedAt,
  });
  const npm = buildCycloneDx({
    kind: "npm",
    rootComponent: { ...rootApplication },
    components: npmComponents,
    generatedAt,
  });
  const container = buildCycloneDx({
    kind: "container",
    rootComponent: {
      type: "container",
      name: "radplan-server",
      version,
      purl: `pkg:oci/radplan-server@${encodeURIComponent(version)}`,
    },
    components: nugetComponents,
    generatedAt,
    properties: [
      { name: "radplan:baseImage", value: BASE_IMAGE },
      { name: "radplan:imageReference", value: containerReference },
    ],
  });

  return { nuget, npm, container };
}

/** Validates the CycloneDX structures we generate/consume. Throws with a precise problem list. */
export function validateCycloneDx(document) {
  const problems = [];
  if (!document || typeof document !== "object" || Array.isArray(document)) {
    throw new Error("SBOM must be a JSON object");
  }
  if (document.bomFormat !== "CycloneDX") problems.push("bomFormat must be 'CycloneDX'");
  if (typeof document.specVersion !== "string" || !/^1\.\d+$/.test(document.specVersion)) {
    problems.push("specVersion must be a CycloneDX 1.x version");
  }
  if (typeof document.serialNumber !== "string" || !/^urn:uuid:[0-9a-f-]{36}$/.test(document.serialNumber)) {
    problems.push("serialNumber must be a urn:uuid identifier");
  }
  if (document.version !== 1) problems.push("version must be 1");
  const metadata = document.metadata;
  if (!metadata || typeof metadata !== "object") {
    problems.push("metadata is required");
  } else {
    if (typeof metadata.timestamp !== "string" || Number.isNaN(Date.parse(metadata.timestamp))) {
      problems.push("metadata.timestamp must be an ISO-8601 timestamp");
    }
    if (!Array.isArray(metadata.tools) || metadata.tools.length === 0) {
      problems.push("metadata.tools must list the generating tool");
    }
    const component = metadata.component;
    if (!component || typeof component !== "object" || typeof component.type !== "string" || typeof component.name !== "string" || !component.name) {
      problems.push("metadata.component requires type and name");
    }
  }
  if (!Array.isArray(document.components)) {
    problems.push("components must be an array");
  } else {
    for (const [index, component] of document.components.entries()) {
      if (!component || typeof component !== "object") {
        problems.push(`components[${index}] must be an object`);
        continue;
      }
      for (const field of ["type", "name", "version", "purl"]) {
        if (typeof component[field] !== "string" || component[field].trim().length === 0) {
          problems.push(`components[${index}].${field} is required`);
        }
      }
      if (typeof component.purl === "string" && !component.purl.startsWith("pkg:")) {
        problems.push(`components[${index}].purl must be a package URL`);
      }
      if (component.hashes !== undefined) {
        if (!Array.isArray(component.hashes)) {
          problems.push(`components[${index}].hashes must be an array`);
        } else {
          for (const [hashIndex, hash] of component.hashes.entries()) {
            if (!hash || typeof hash.alg !== "string" || !/^[0-9a-f]+$/.test(hash.content ?? "")) {
              problems.push(`components[${index}].hashes[${hashIndex}] requires alg and lowercase hex content`);
            }
          }
        }
      }
    }
  }
  if (problems.length > 0) throw new Error(`Invalid CycloneDX SBOM: ${problems.join("; ")}`);
  return true;
}

function writeTextAtomically(filePath, content) {
  const temporaryPath = `${filePath}.${process.pid}.tmp`;
  writeFileSync(temporaryPath, content, "utf8");
  renameSync(temporaryPath, filePath);
}

export function writeSbomBundle(outputDirectory, bundle) {
  const directory = resolve(outputDirectory);
  mkdirSync(directory, { recursive: true });
  for (const kind of ["nuget", "npm", "container"]) {
    validateCycloneDx(bundle[kind]);
    writeTextAtomically(join(directory, SBOM_FILES[kind]), `${JSON.stringify(bundle[kind], null, 2)}\n`);
  }
  return Object.fromEntries(Object.entries(SBOM_FILES).map(([kind, fileName]) => [kind, join(directory, fileName)]));
}

function parseCliArguments(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index += 1) {
    const flag = argv[index];
    const value = argv[index + 1];
    if (!flag.startsWith("--") || value === undefined || value.startsWith("--")) {
      throw new Error(`Invalid argument: ${flag}`);
    }
    options[flag.slice(2)] = value;
    index += 1;
  }
  return options;
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  try {
    const options = parseCliArguments(process.argv.slice(2));
    for (const required of ["output", "version", "pnpm-lock", "nuget-list"]) {
      if (!options[required]) throw new Error(`Missing --${required}`);
    }
    const bundle = buildSbomBundle({
      version: options.version,
      generatedAt: options["generated-at"] ?? new Date().toISOString(),
      pnpmLockContent: readFileSync(options["pnpm-lock"], "utf8"),
      nugetPackageList: readFileSync(options["nuget-list"], "utf8"),
      containerImage: options["container-image"],
    });
    writeSbomBundle(options.output, bundle);
    console.log(
      `Wrote SBOMs: nuget ${bundle.nuget.components.length} component(s), npm ${bundle.npm.components.length} component(s), container ${bundle.container.components.length} component(s) → ${options.output}`,
    );
  } catch (error) {
    console.error(`generate-sbom: ${error.message}`);
    process.exitCode = 1;
  }
}
