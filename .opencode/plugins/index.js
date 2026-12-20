import fs from "node:fs";
import path from "node:path";

const blockedCommands = [
  { why: "git push", re: /\bgit\s+push(?:\s|$)/i },
  { why: "destructive git reset/clean", re: /\bgit\s+(?:reset\s+--hard|clean\s+-[a-z]*f)/i },
  { why: "recursive delete", re: /(?:^|[;&|]\s*)rm\s+(?:-[a-z]*r[a-z]*f|-[a-z]*f[a-z]*r|-rf?)\b/i },
  { why: "external download", re: /(?:^|[;&|]\s*)(?:curl|wget)\s+/i },
  { why: "terraform apply/destroy", re: /\bterraform\s+(?:apply|destroy)\b/i },
  { why: "kubectl mutation", re: /\bkubectl\s+(?:apply|delete|patch)\b/i },
  { why: "aws cloudformation deploy/delete", re: /\baws\s+cloudformation\s+(?:deploy|delete-stack)\b/i },
  { why: "docker push", re: /\bdocker\s+push\b/i },
  { why: "secret file read", re: /\b(?:cat|head|tail|less|sed|awk|grep|rg)\b[^;&|]*\s(?:\.\/)?(?:\.env(?:\.[^\s]*)?|\.neon)\b/i },
  { why: "environment dump", re: /(?:^|[;&|]\s*)printenv\b/i },
];

const blockedWrites = /(^|\/)(?:\.env(?:\.[^/]*)?|\.neon|\.opencode)(\/|$)/i;

function commandOf(args) {
  return typeof args?.command === "string" ? args.command : "";
}

function block(tool, args) {
  if (tool === "shell" || tool === "bash") {
    const command = commandOf(args);
    for (const rule of blockedCommands) {
      if (rule.re.test(command)) {
        throw new Error(`Blocked by clinic guardrails (${rule.why}): ${command.slice(0, 200)}`);
      }
    }
  }

  if (tool === "write" || tool === "edit" || tool === "patch") {
    const file = args?.filePath ?? args?.path ?? "";
    if (typeof file === "string" && blockedWrites.test(file)) {
      throw new Error(`Blocked by clinic guardrails (protected file): ${file}`);
    }
  }
}

function summarize(tool, args) {
  if (tool === "shell" || tool === "bash") return { command: commandOf(args).slice(0, 1000) };
  if (tool === "write" || tool === "edit" || tool === "patch") {
    return { path: args?.filePath ?? args?.path ?? "" };
  }
  return null;
}

function audit(directory, tool, args, sessionID, agent) {
  const target = summarize(tool, args);
  if (!target) return;

  try {
    const root = directory && fs.existsSync(path.join(directory, ".opencode")) ? directory : process.cwd();
    const file = path.join(root, ".opencode", "audit.log");
    const record = {
      timestamp: new Date().toISOString(),
      tool,
      agent: agent ?? "unknown",
      sessionID: sessionID ?? "unknown",
      ...target,
    };
    fs.appendFileSync(file, `${JSON.stringify(record)}\n`);
  } catch {
    // Audit logging is supplementary; never fail a tool call because logging failed.
  }
}

const plugin = {
  id: "clinic-guard",

  async setup(ctx) {
    if (!ctx?.tool?.hook) return;
    await ctx.tool.hook("execute.before", async (event) => {
      const tool = event?.tool ?? "";
      const args = event?.input ?? {};
      const directory = ctx.directory ?? ctx.location?.directory ?? process.cwd();
      audit(directory, tool, args, event?.sessionID, event?.agent);
      block(tool, args);
    });
  },

  async server({ directory } = {}) {
    return {
      "tool.execute.before": async (input, output) => {
        const tool = input?.tool ?? "";
        const args = output?.args ?? {};
        audit(directory ?? process.cwd(), tool, args, input?.sessionID, "v1");
        block(tool, args);
      },
    };
  },
};

export default plugin;
