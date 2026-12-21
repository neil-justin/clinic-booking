import fs from "node:fs";
import path from "node:path";

const blockedWrites = [
  /(^|\/)(?:\.env(?:\.[^/]*)?|\.neon|\.opencode|secrets)(\/|$)/i,
  /(^|\/)terraform\.tfvars$/i,
  /\.(?:tfstate[^/]*|tfplan|pem|key)$/i,
  /(^|\/)(?:\.aws|\.ssh|\.config\/gcloud|\.azure|\.kube|\.gnupg)(\/|$)/i,
];

function block(tool, args) {
  if (tool === "write" || tool === "edit" || tool === "patch") {
    const file = args?.filePath ?? args?.path ?? "";
    if (typeof file === "string" && blockedWrites.some((re) => re.test(file))) {
      throw new Error(`Blocked by clinic guardrails (protected config file): ${file}`);
    }
  }
}

function summarize(tool, args) {
  if (tool === "shell" || tool === "bash") {
    return { command: typeof args?.command === "string" ? args.command.slice(0, 1000) : "" };
  }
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
