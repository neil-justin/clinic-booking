# Changelog

## [0.5.0](https://github.com/neil-justin/clinicq/compare/v0.4.0...v0.5.0) (2026-12-25)


### Features

* add delivery gates and auth hardening ([eeda8af](https://github.com/neil-justin/clinicq/commit/eeda8af92921cad8aa5bbcfc6641163b392f445e))
* **assistant:** add booking assistant over Groq tool calls ([70db878](https://github.com/neil-justin/clinicq/commit/70db87854e1b951df26bccdb08093f9a2f3e9c61))
* **assistant:** cap request rate and daily token spend ([33c675b](https://github.com/neil-justin/clinicq/commit/33c675bfdb29b0a9af6ac631f5f50e0a1f28650d))
* **assistant:** fall back to slot search when the model is down ([5a8dbdc](https://github.com/neil-justin/clinicq/commit/5a8dbdc3a7c271c2cc216d3f39f4da15532a6bf1))
* **assistant:** ground policy answers with pgvector retrieval ([39c70cc](https://github.com/neil-justin/clinicq/commit/39c70cc4a566d4c685317a9ce3e683bb03ea5973))
* **assistant:** guard prompt injection and ungrounded replies ([5d359cb](https://github.com/neil-justin/clinicq/commit/5d359cb8794797ca1b77c87409d55fdcf1e607ae))
* **assistant:** share daily token budget across replicas ([f9ab9ab](https://github.com/neil-justin/clinicq/commit/f9ab9abdf1b299bd154c82c9f6640f19520e728b))
* audit trail and retention purge ([3644789](https://github.com/neil-justin/clinicq/commit/3644789a471e114a6bb61499a5f346a367ead3a2))
* **audit:** add patient-data audit log and retention purge ([04f42f0](https://github.com/neil-justin/clinicq/commit/04f42f0572f2282449d4eb9ae08bc9ae3471d009))
* **auth:** add patient and staff bearer authentication ([188fb19](https://github.com/neil-justin/clinicq/commit/188fb192fcdf6f5bb34cbd7e4b2fd949fe57c4ba))
* **auth:** add token revocation and login throttle ([8e9365f](https://github.com/neil-justin/clinicq/commit/8e9365f6eacd62b52053bb6e0300f93fe22c1b1f))
* **bookings:** add booking abuse controls ([267231b](https://github.com/neil-justin/clinicq/commit/267231b466b2b3b06df34cb80a6914f7609b0b2e))
* **bookings:** add booking abuse controls ([0403121](https://github.com/neil-justin/clinicq/commit/040312152bbb4c03943127b51a535e5f10070114))
* **bookings:** partition bookings and archive closed months ([daf2e7a](https://github.com/neil-justin/clinicq/commit/daf2e7a3551712675cbcf2189e5ebcc5c62dc1e3))
* **bookings:** partition bookings and archive closed months ([d826cc4](https://github.com/neil-justin/clinicq/commit/d826cc4d696b4ff77e700cfcec07dcd7bcf71696))
* **bookings:** serialize writes and guard reschedules with etag ([f4a1194](https://github.com/neil-justin/clinicq/commit/f4a119422301b73298d5cb23748b2f5296607460))
* **bookings:** serialize writes and guard reschedules with etag ([b299ba0](https://github.com/neil-justin/clinicq/commit/b299ba037cf75e8e92b473e4ddf4c4e4f64d7dc7))
* cache key prefix for shared Redis environments ([e6289c7](https://github.com/neil-justin/clinicq/commit/e6289c7955d098ad060eaa1f20958bf660bf1e5e))
* **cache:** add edge cache headers and public compression ([2733b73](https://github.com/neil-justin/clinicq/commit/2733b73d5bdfdfdfcfb9497cefca2bdc71c1c9c1))
* **cache:** add key prefix for shared redis environments ([b9c619e](https://github.com/neil-justin/clinicq/commit/b9c619e101049b5c0eafae8f2dfe9b75516984e6))
* **cache:** add versioned redis cache for slot search ([eff68ca](https://github.com/neil-justin/clinicq/commit/eff68cae6061c427e47deaa3f5a696d93dfe5166))
* **db:** add read-only Postgres login ([9802924](https://github.com/neil-justin/clinicq/commit/98029248338f0dfdc6ebed2ec3d7c986b4630678))
* **deploy:** smoke check and roll back failed production deploys ([17519c6](https://github.com/neil-justin/clinicq/commit/17519c642631af37974effd24abcaa3600522780))
* **edge:** add Cloudflare edge cache and public response compression ([e56839a](https://github.com/neil-justin/clinicq/commit/e56839a5f1ba12f673181c19617a426385fb5c85))
* **edge:** add cloudflare worker cache in front of api ([66eeee0](https://github.com/neil-justin/clinicq/commit/66eeee0f55dd7b71c0721eb702b0628704a203dc))
* **flags:** expire feature flags ([0720e9d](https://github.com/neil-justin/clinicq/commit/0720e9d84d70affc98824980fc92b74f727773f7))
* **health:** expose image version from health endpoint ([0371e44](https://github.com/neil-justin/clinicq/commit/0371e4428a44a8ac72780f79f3f4505472690e03))
* **health:** split liveness and readiness with dependency checks ([c20da03](https://github.com/neil-justin/clinicq/commit/c20da0358be06289df22e24f68a26542350ce6ae))
* **health:** split liveness and readiness with dependency checks ([bf91623](https://github.com/neil-justin/clinicq/commit/bf9162337ca464d0f94e9b8be8bb843b05f03b1c))
* **infra:** manage live resources with terraform ([6a5fb15](https://github.com/neil-justin/clinicq/commit/6a5fb15956439ba38f9f1e4df6c604f3d251e6ba))
* **observability:** add local prometheus grafana and jaeger stack ([54ae203](https://github.com/neil-justin/clinicq/commit/54ae20342016d0da43be4ae0859fdffaa56fa988))
* **observability:** audit and prune Grafana alert config ([141ba55](https://github.com/neil-justin/clinicq/commit/141ba55c8b625567b3814a6cf92928f42ca21e35))
* **observability:** measure SLO over 13 days ([04bfaf7](https://github.com/neil-justin/clinicq/commit/04bfaf712f7f6e39f2f0cf6108657c2b11c6f21a))
* **observability:** validate production rules against SLO definition ([8950e23](https://github.com/neil-justin/clinicq/commit/8950e2315168d4a6857e8a76567f3e69c9abbfed))
* **openapi:** declare bearer auth and idempotency header ([32ae4dc](https://github.com/neil-justin/clinicq/commit/32ae4dc4e1a8e72e17c17f187fca82f46b3bf608))
* **ops:** add scripted runbook checks ([3785f8e](https://github.com/neil-justin/clinicq/commit/3785f8e1503d5c6ca27f09adb6f78edb90cc0751))
* partial indexes for slot search ([f85d0c4](https://github.com/neil-justin/clinicq/commit/f85d0c4d1479824d618d88595b77e4e002441932))
* **platform:** trust forwarded headers only from configured proxies ([d1e9375](https://github.com/neil-justin/clinicq/commit/d1e9375651ebbfbbab1efc641d8f34d6e490b570))
* redis slot-search cache with invalidation and conditional GET ([764a709](https://github.com/neil-justin/clinicq/commit/764a70921c59b0cb5ce12c5736f75ef444946662))
* **security:** add baseline response security headers ([66c282c](https://github.com/neil-justin/clinicq/commit/66c282c1211889bbe632956111159cd4cac1ad2b))
* **slots:** add partial indexes for slot search ([91fc7b1](https://github.com/neil-justin/clinicq/commit/91fc7b12e2c25d020d03a74a9541acedab08e86d))
* **time:** use clinic timezone and injected clock for availability ([3dde30f](https://github.com/neil-justin/clinicq/commit/3dde30fa0226b369ca1e531b0c368c225feeef5e))
* **time:** use clinic timezone and injected clock for availability ([0aa1f5d](https://github.com/neil-justin/clinicq/commit/0aa1f5dad317650120db48d028082a4484b18003))
* **traffic:** share rate and concurrency limits through redis ([3e92114](https://github.com/neil-justin/clinicq/commit/3e92114aaef286e1e9470c9aa3a1388403300384))
* **traffic:** share rate and concurrency limits through Redis ([69b88ac](https://github.com/neil-justin/clinicq/commit/69b88ac31725d1d2b922406173121576180b0b60))
* **waitlist:** fence outbox claims with leases and tokens ([1bffa1a](https://github.com/neil-justin/clinicq/commit/1bffa1af1413fb0ef631d6852615ff13c75052f1))
* **waitlist:** notify waitlisted patients through a transactional outbox ([043d879](https://github.com/neil-justin/clinicq/commit/043d8791f910ada2f5f5872bf1e6a4cd3f18e44b))
* **waitlist:** park poison outbox messages and surface lag ([a655e6d](https://github.com/neil-justin/clinicq/commit/a655e6dc5c496ff353972ffdd4c34b94eb496e78))


### Bug Fixes

* **bookings:** close reschedule cap and waitlist hold bypasses ([adeeacc](https://github.com/neil-justin/clinicq/commit/adeeacca530d0d94c26166d28662d3afb7bb5dbe))
* **cache:** keep edge ttl within origin fresh window ([d44f5eb](https://github.com/neil-justin/clinicq/commit/d44f5eb69c3914c0471b9a5742b8f70618928c3c))
* **cache:** keep request timeout when failed connect tears down ([837d8f3](https://github.com/neil-justin/clinicq/commit/837d8f3705487c614a1498c7d1cd40ca1616d29b))
* **ci:** give each ZAP API scan its own port ([d4a3846](https://github.com/neil-justin/clinicq/commit/d4a384609308404811f7e8d7a97370450e90cb9d))
* **ci:** give each ZAP API scan its own port ([24eebf3](https://github.com/neil-justin/clinicq/commit/24eebf3aa01b17d65e7c6dfee53ccf22950be1c9))
* **containers:** include tzdata in runtime image ([9096af9](https://github.com/neil-justin/clinicq/commit/9096af9db4ba96540d4c42419b81c23ee9b1d151))
* **db:** keep booking abuse index changes online-safe ([62f2f70](https://github.com/neil-justin/clinicq/commit/62f2f70cce0fc66938b754fce2c0f2303951bbff))
* **db:** wait longer for cold database on startup ([54a6e14](https://github.com/neil-justin/clinicq/commit/54a6e14922d0c80c268c3e9ac0ac51f750dace11))
* **deploy:** check readiness on Render health checks ([47e12c2](https://github.com/neil-justin/clinicq/commit/47e12c2b8c4b4cc9e2bc5c46e83905daebc2446f))
* **deploy:** keep Render health checks on liveness for rollout ([6b8985e](https://github.com/neil-justin/clinicq/commit/6b8985ecdfcefbca9405e72b63b2f9e0502e2bbb))
* **deploy:** survive cold database startup and fail fast on staging deploys ([44d4623](https://github.com/neil-justin/clinicq/commit/44d46230d27ca17c7a068640e915a38377ae5a25))
* **githooks:** keep pre-commit fast and worktree-safe ([1ac0bbc](https://github.com/neil-justin/clinicq/commit/1ac0bbc988f39381bb730e3f990edbed5a3a33f0))
* **githooks:** keep pre-commit fast and worktree-safe ([2a6f72b](https://github.com/neil-justin/clinicq/commit/2a6f72bbcfb4335d79ba1de85cb43d2ed4abc381))
* **observability:** point prod health check at live URL ([ecf2fc1](https://github.com/neil-justin/clinicq/commit/ecf2fc1a1bfbb51c23bd809d9e65bc054194ba47))
* **observability:** point prod health check at live URL ([faab98a](https://github.com/neil-justin/clinicq/commit/faab98ae2c4ce40c82bf7094eb465ee4736d8d3d))
* **traffic:** exempt anonymous public slot search from rate limit ([21460d5](https://github.com/neil-justin/clinicq/commit/21460d5c6392129079aef478c5ead7749ee598d0))
* **traffic:** exempt anonymous public slot search from rate limit ([dc27cce](https://github.com/neil-justin/clinicq/commit/dc27cce25018856709161d0eb5cf06e326b863c3))


### Reverts

* cache key prefix and document Layerbase redis ([0b28674](https://github.com/neil-justin/clinicq/commit/0b28674172cbf5c8d376b26c13a102a8cb206d8d))

## [0.4.0](https://github.com/neil-justin/clinic-booking/compare/v0.3.0...v0.4.0) (2026-12-17)


### Features

* **resilience:** add request deadlines and outbound retry breaker ([cb7c858](https://github.com/neil-justin/clinic-booking/commit/cb7c85867d1b4e59b952542fd6d11b35dbfd6219))

## [0.3.0](https://github.com/neil-justin/clinic-booking/compare/v0.2.0...v0.3.0) (2026-12-15)


### Features

* **doctors:** add contract migration for full name ([01321d6](https://github.com/neil-justin/clinic-booking/commit/01321d6d25dd3acd351c38eb0e9e931bc9d2c96d))
* **doctors:** expand doctor name to full name ([8d45542](https://github.com/neil-justin/clinic-booking/commit/8d45542ff714ac34eb7d735282d7f43eb4fcd1fc))
* **observability:** add structured logs traces and metrics ([3b72ca6](https://github.com/neil-justin/clinic-booking/commit/3b72ca6cd538064304fb8226095c966e63dd02ec))
* **observability:** define availability and slot search SLOs ([c1ade97](https://github.com/neil-justin/clinic-booking/commit/c1ade973ed93dc5743422bb56a4b28e0d17aaff6))
* **observability:** provision SLO dashboard alerts and uptime check ([b6b44da](https://github.com/neil-justin/clinic-booking/commit/b6b44da7969336243825fc6673c7b26de6cdee8c))

## [0.2.0](https://github.com/neil-justin/clinic-booking/compare/v0.1.0...v0.2.0) (2026-12-15)


### Features

* **feature-flags:** evaluate flags per cohort by hash ([39d4988](https://github.com/neil-justin/clinic-booking/commit/39d4988356286e1683ddffbc1ab01be2c12c429c))
* **slot-search:** add cutoff filter helper ([2d0a74c](https://github.com/neil-justin/clinic-booking/commit/2d0a74c79749549db60872d3c2fd14e8128cbd2e))
* **slots:** hide same-day slots behind feature flag ([11092c0](https://github.com/neil-justin/clinic-booking/commit/11092c089600ceaf39aacee15f93f7c4e7fc9b92))

## 0.1.0 (2026-12-13)


### Features

* **api:** add versioned slot and booking endpoints ([a6d659b](https://github.com/neil-justin/clinic-booking/commit/a6d659b979e3fa6a8ae37f0233f32602ce5c952c))
* **api:** announce a sunset version with deprecation headers ([c6e70c2](https://github.com/neil-justin/clinic-booking/commit/c6e70c21a1866d48431a1905676350bb9d7a74fa))
* **api:** drain in-flight requests before shutdown ([000f80f](https://github.com/neil-justin/clinic-booking/commit/000f80f80ca9bd98456e308b10a34f53ad86fc83))
* **api:** publish the generated OpenAPI contract ([287deb4](https://github.com/neil-justin/clinic-booking/commit/287deb4e9bd5d9afd6c8b29c85a56690feb815db))
* **aws:** add the cost budget and its notification ([e028763](https://github.com/neil-justin/clinic-booking/commit/e02876303d5611e4083eb933ae6189d8c7d67fac))
* **aws:** add the role trust and push policies as files ([6a7d523](https://github.com/neil-justin/clinic-booking/commit/6a7d52307297b726d570660ec68b245990ddf55e))
* **aws:** deploy every stack from one parent template ([10ae5b5](https://github.com/neil-justin/clinic-booking/commit/10ae5b56c3b46021d3ff3723bfeb2b35d9d4f7c7))
* **aws:** describe the lab network and its load balancer ([29097da](https://github.com/neil-justin/clinic-booking/commit/29097daddcb4eaaf4b146754826f9002e87e9568))
* **aws:** run the api against rds with injected credentials ([a4d67a3](https://github.com/neil-justin/clinic-booking/commit/a4d67a3ebc1ebdbc78f8984fcb10cef8e412fe74))
* **aws:** run the image on a fargate service behind the balancer ([d2db137](https://github.com/neil-justin/clinic-booking/commit/d2db1377423f6ec1b63cf607b85400c0e7d6bd76))
* **aws:** trust this repository through an oidc role ([8d12825](https://github.com/neil-justin/clinic-booking/commit/8d12825feec2684ac5704dd1303eef5fcee01756))
* **config:** accept a postgres url connection string ([b5fccf1](https://github.com/neil-justin/clinic-booking/commit/b5fccf122324327b3906de80996d7c5204952d2b))
* **db:** migrate on startup under an advisory lock ([5eca645](https://github.com/neil-justin/clinic-booking/commit/5eca64597981e18b55ce1864f40eefdd27dea347))
* **deploy:** describe the render service as a blueprint ([f6b5c85](https://github.com/neil-justin/clinic-booking/commit/f6b5c859d96a62a3b493e4f49ac9a914313c8935))
* **host:** serve health endpoint from a web host ([23734ae](https://github.com/neil-justin/clinic-booking/commit/23734ae9e571d921974d78b30f806a4f2f37a7c3))
* **ids:** create uuidv7 identifiers in one place ([99453f0](https://github.com/neil-justin/clinic-booking/commit/99453f077a822fdddc72e5934f6eb1ea3f3ed417))
* **schema:** add clinic entities and db context ([c373fea](https://github.com/neil-justin/clinic-booking/commit/c373fead04a28c3584541888813acc21f6361ce6))
* **schema:** add initial clinic migration ([4b9d800](https://github.com/neil-justin/clinic-booking/commit/4b9d8003df770c8fbac2c496efd9800c9dda9103))
* **schema:** store idempotency key responses ([0b898e0](https://github.com/neil-justin/clinic-booking/commit/0b898e0d443d19b32526f75b5f2b53d67153b826))
* **slot-search:** filter available slots by utc date and doctor ([73628c5](https://github.com/neil-justin/clinic-booking/commit/73628c5c5916301123fe173f4333daed9bd02c57))


### Bug Fixes

* **aws:** pin the immutable subject the token actually carries ([a8e9d0a](https://github.com/neil-justin/clinic-booking/commit/a8e9d0a2715fddd61cc7edd78e7045c99bce3bd1))
* **deploy:** run the service in the same region as its database ([f38f3b3](https://github.com/neil-justin/clinic-booking/commit/f38f3b3aa6dc177f40b64e004f5cb04507811253))
