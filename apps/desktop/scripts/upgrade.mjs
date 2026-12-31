import {
  UpdateError,
  activateUpdate,
  readInstallationStatus,
  recoverInterrupted,
  repairInstallation,
  rollbackUpdate,
  stageUpdate,
} from "../updater/update-controller.mjs";

function parse(args) {
  const options = {};
  for (let index = 0; index < args.length; index += 2) {
    if (!args[index]?.startsWith("--") || args[index + 1] === undefined) throw new Error("Use --name value pairs");
    options[args[index].slice(2)] = args[index + 1];
  }
  return options;
}

const [command, ...rest] = process.argv.slice(2);
try {
  const options = parse(rest);
  const root = options.root;
  let result;
  switch (command) {
    case "status":
      result = readInstallationStatus(root);
      break;
    case "stage":
      result = stageUpdate(root, {
        version: options.version,
        artifactPath: options.artifact,
        manifestPath: options.manifest,
        platform: options.platform,
        trustedKeysDirectory: options["trusted-keys"],
      });
      break;
    case "activate":
      result = activateUpdate(root, options.version, {}, options.platform);
      break;
    case "rollback":
      result = rollbackUpdate(root);
      break;
    case "repair":
      result = repairInstallation(root);
      break;
    case "recover":
      result = recoverInterrupted(root);
      break;
    default:
      throw new UpdateError("unknown_command", `Unknown updater command '${command ?? ""}'.`, "Use status, stage, activate, rollback, repair or recover.");
  }
  console.log(JSON.stringify(result, null, 2));
} catch (error) {
  const payload = error instanceof UpdateError
    ? { error: error.code, message: error.message, remediation: error.remediation, rolledBack: error.rolledBack }
    : { error: "unexpected_error", message: error instanceof Error ? error.message : String(error) };
  console.error(JSON.stringify(payload, null, 2));
  process.exitCode = 1;
}
