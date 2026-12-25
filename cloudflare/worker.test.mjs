import assert from "node:assert/strict";
import test from "node:test";
import worker, { isPublicSlotSearch } from "./src/index.js";

const ORIGIN = "https://origin.example.test";
const originalFetch = globalThis.fetch;

function reply(headers, status = 200, body = "{}") {
  return new Response(body, { status, headers });
}

function stubOrigin(response) {
  let seen;
  globalThis.fetch = async (request) => {
    seen = request;
    return response;
  };
  return () => seen;
}

test.afterEach(() => {
  globalThis.fetch = originalFetch;
});

test("public slot search keeps origin cache, vary and compression headers", async () => {
  const seen = stubOrigin(reply({
    "Cache-Control": "public, max-age=5, stale-while-revalidate=55",
    "CDN-Cache-Control": "public, max-age=5, stale-while-revalidate=55",
    "Vary": "Accept-Encoding",
    "Content-Encoding": "br",
    "ETag": "\"abc\"",
  }));
  const request = new Request("https://edge.example.test/v1/slots?date=2027-02-01", {
    headers: { "Accept-Encoding": "br" },
  });

  const response = await worker.fetch(request, { ORIGIN_URL: ORIGIN });

  assert.equal(response.headers.get("Cache-Control"), "public, max-age=5, stale-while-revalidate=55");
  assert.equal(response.headers.get("CDN-Cache-Control"), "public, max-age=5, stale-while-revalidate=55");
  assert.equal(response.headers.get("Vary"), "Accept-Encoding");
  assert.equal(response.headers.get("Content-Encoding"), "br");
  assert.equal(response.headers.get("ETag"), "\"abc\"");
  assert.equal(seen().url, "https://origin.example.test/v1/slots?date=2027-02-01");
});

test("non-public API routes are forced to no-store", async () => {
  stubOrigin(reply({
    "Cache-Control": "public, max-age=5",
    "CDN-Cache-Control": "public, max-age=5",
  }, 401));
  const request = new Request("https://edge.example.test/v1/bookings/123", {
    headers: { Authorization: "Bearer token" },
  });

  const response = await worker.fetch(request, { ORIGIN_URL: ORIGIN });

  assert.equal(response.status, 401);
  assert.equal(response.headers.get("Cache-Control"), "no-store");
  assert.equal(response.headers.get("CDN-Cache-Control"), null);
});

test("public slot search errors and non-public methods are not cached", async () => {
  stubOrigin(reply({}, 405));
  const badMethod = await worker.fetch(
    new Request("https://edge.example.test/v1/slots?date=2027-02-01", { method: "POST" }),
    { ORIGIN_URL: ORIGIN },
  );
  assert.equal(badMethod.headers.get("Cache-Control"), "no-store");

  stubOrigin(reply({ "Cache-Control": "public, max-age=5" }, 400));
  const badDate = await worker.fetch(
    new Request("https://edge.example.test/v1/slots?date=bad"),
    { ORIGIN_URL: ORIGIN },
  );
  assert.equal(badDate.headers.get("Cache-Control"), "no-store");
});

test("public slot search predicate only matches GET and HEAD on /v1/slots", () => {
  assert.equal(isPublicSlotSearch(new Request("https://edge.example.test/v1/slots?date=2027-02-01")), true);
  assert.equal(isPublicSlotSearch(new Request("https://edge.example.test/v1/slots?date=2027-02-01", { method: "HEAD" })), true);
  assert.equal(isPublicSlotSearch(new Request("https://edge.example.test/v1/slots?date=2027-02-01", { method: "POST" })), false);
  assert.equal(isPublicSlotSearch(new Request("https://edge.example.test/v1/slots/extra")), false);
});
