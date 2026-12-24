const PUBLIC_SLOT_PATH = "/v1/slots";
const PUBLIC_METHODS = new Set(["GET", "HEAD"]);

export function isPublicSlotSearch(request) {
  const url = new URL(request.url);
  return PUBLIC_METHODS.has(request.method) && url.pathname === PUBLIC_SLOT_PATH;
}

function hasPublicCachePolicy(response) {
  const policy = [
    response.headers.get("CDN-Cache-Control"),
    response.headers.get("Cache-Control"),
  ]
    .filter(Boolean)
    .join(",")
    .toLowerCase();
  return policy.includes("public") &&
    !/(?:^|,)\s*(?:no-store|private)\b/.test(policy);
}

function withoutCache(response) {
  const headers = new Headers(response.headers);
  headers.set("Cache-Control", "no-store");
  headers.delete("CDN-Cache-Control");
  headers.delete("Cloudflare-CDN-Cache-Control");
  const body = response.status === 204 || response.status === 304 ? null : response.body;
  return new Response(body, {
    status: response.status,
    statusText: response.statusText,
    headers,
  });
}

export default {
  async fetch(request, env) {
    const incoming = new URL(request.url);
    const target = new URL(incoming.pathname + incoming.search, env.ORIGIN_URL);
    const upstream = await fetch(new Request(target, request));

    if (isPublicSlotSearch(request) && upstream.ok && hasPublicCachePolicy(upstream)) {
      return upstream;
    }
    return withoutCache(upstream);
  },
};
