import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, it } from "node:test";
import { parse as parseYaml } from "yaml";

const repositoryRoot = join(dirname(fileURLToPath(import.meta.url)), "..", "..", "..");
const observabilityRoot = join(repositoryRoot, "deployment", "observability");

// Documented instrument catalog (docs/architecture/observability.md). Prom scrape names are the
// Prometheus normalizations of the documented meters; "up" is a reserved Prometheus-generated
// metric; http_server_request_duration_seconds comes from the ASP.NET Core hosting
// instrumentation enabled by T1.5.2.
const DOCUMENTED_METRICS = new Set([
  "up",
  "http_server_request_duration_seconds",
  "radplan_server_operations",
  "radplan_server_operation_duration_seconds",
  "radplan_server_readiness",
  "radplan_artifacts_quarantined",
  "radplan_audit_chain_verifications",
]);

function readObservabilityFile(...segments) {
  return readFileSync(join(observabilityRoot, ...segments), "utf8");
}

function metricTokens(expr) {
  // PromQL tokens that look like metric names, normalized to the documented base instrument:
  // Prometheus appends _total to counters and _count/_bucket/_sum to histograms, so the catalog
  // check compares against the base name.
  const keywords = new Set(["vector", "rate", "increase", "sum", "by", "min", "max", "avg", "and", "or", "unless", "for", "on", "ignoring", "group_left", "group_right", "offset", "le", "clamp_min", "histogram_quantile", "http_response_status_code"]);
  const suffixes = /(_total|_count|_bucket|_sum|_max)$/;
  const tokens = [...expr.matchAll(/[a-zA-Z_][a-zA-Z0-9_]*/g)].map((match) => match[0]);
  return tokens
    .filter((token) => !keywords.has(token) && token.includes("_"))
    .map((token) => token.replace(suffixes, ""));
}

describe("observability configuration (T1.5.4)", () => {
  it("prometheus scrape and alert rule files parse as YAML and reference the configured job", () => {
    const config = parseYaml(readObservabilityFile("prometheus", "prometheus.yml"));
    assert.equal(config.global.scrape_interval, "30s");
    const scrape = config.scrape_configs.find((entry) => entry.job_name === "radplan-server");
    assert.ok(scrape, "radplan-server scrape job must be configured");
    assert.equal(scrape.metrics_path, "/metrics");
    assert.ok(config.rule_files.some((rule) => String(rule).includes("rules-radplan.yml")));

    const rules = parseYaml(readObservabilityFile("prometheus", "rules-radplan.yml"));
    assert.ok(rules.groups.length >= 3);
  });

  it("every alert carries severity, summary and a runbook link, and only documented metrics", () => {
    const rules = parseYaml(readObservabilityFile("prometheus", "rules-radplan.yml"));
    const alerts = rules.groups.flatMap((group) => group.rules);

    assert.ok(alerts.length >= 8, `expected the documented alarm catalog, found ${alerts.length}`);
    const requiredAlerts = [
      "RadPlanServiceDown",
      "RadPlanReadinessDegraded",
      "RadPlanDatabaseUnreachable",
      "RadPlanAuditSchemaDegraded",
      "RadPlanArtifactVerificationFailure",
      "RadPlanAuditChainVerificationFailed",
      "RadPlanElevated5xxRate",
    ];
    for (const name of requiredAlerts) {
      const alert = alerts.find((entry) => entry.alert === name);
      assert.ok(alert, `missing alert ${name}`);
      assert.ok(["page", "ticket", "info"].includes(alert.labels?.severity), `${name} severity must be page/ticket/info`);
      assert.ok(alert.annotations?.summary?.length > 10, `${name} needs a summary`);
      assert.match(alert.annotations?.runbook_url ?? "", /#.+$/, `${name} needs a runbook anchor`);
    }

    const severities = alerts.map((alert) => alert.labels?.severity);
    assert.ok(severities.includes("page") && severities.includes("ticket") && severities.includes("info"),
      "the catalog must include page, ticket and info severities");

    for (const alert of alerts) {
      for (const token of metricTokens(alert.expr)) {
        assert.ok(
          DOCUMENTED_METRICS.has(token),
          `${alert.alert} references undocumented metric '${token}' (no dangling alarms)`,
        );
      }
    }
  });

  it("queue/GPU/DICOM sources are explicit not_available placeholders with an activation path", () => {
    const rulesText = readObservabilityFile("prometheus", "rules-radplan.yml");
    const dashboardText = readObservabilityFile("grafana", "radplan-operations.json");

    assert.match(rulesText, /not_available/);
    assert.match(rulesText, /F4\.2/);
    for (const source of ["Queue depth", "GPU health", "DICOM transfer failures"]) {
      assert.match(dashboardText, new RegExp(source), `dashboard must carry the ${source} placeholder`);
    }
    assert.match(dashboardText, /Activation path/);
  });

  it("grafana dashboard JSON parses and only queries documented metrics", () => {
    const dashboard = JSON.parse(readObservabilityFile("grafana", "radplan-operations.json"));
    assert.equal(dashboard.title, "RadPlan Operations");
    assert.ok(Array.isArray(dashboard.panels) && dashboard.panels.length >= 10);

    for (const panel of dashboard.panels) {
      for (const target of panel.targets ?? []) {
        if (typeof target.expr === "string") {
          for (const token of metricTokens(target.expr)) {
            assert.ok(DOCUMENTED_METRICS.has(token), `${panel.title} queries undocumented metric '${token}'`);
          }
        }
      }
    }
  });

  it("monitoring files contain no PHI-like keys or secret values", () => {
    const files = [
      ["prometheus", "prometheus.yml"],
      ["prometheus", "rules-radplan.yml"],
      ["grafana", "datasource.yml"],
      ["grafana", "radplan-operations.json"],
    ];
    const phiPattern = /(patient|accession|mrn|birthdate|date_of_birth|diagnosis)/i;
    const secretPattern = /(password|secret|api[_-]?key|bearer|token\s*[:=]\s*\S)/i;

    for (const segments of files) {
      const text = readObservabilityFile(...segments);
      const label = segments.join("/");
      assert.doesNotMatch(text, phiPattern, `${label} must not embed PHI-like content`);
      assert.doesNotMatch(text, secretPattern, `${label} must not embed credentials`);
    }
  });
});
