# Changelog

## [0.5.0](https://github.com/neil-justin/clinic-booking/compare/v0.4.0...v0.5.0) (2026-12-19)


### Features

* **assistant:** add booking assistant over Groq tool calls ([70db878](https://github.com/neil-justin/clinic-booking/commit/70db87854e1b951df26bccdb08093f9a2f3e9c61))
* **assistant:** cap request rate and daily token spend ([33c675b](https://github.com/neil-justin/clinic-booking/commit/33c675bfdb29b0a9af6ac631f5f50e0a1f28650d))
* **assistant:** fall back to slot search when the model is down ([5a8dbdc](https://github.com/neil-justin/clinic-booking/commit/5a8dbdc3a7c271c2cc216d3f39f4da15532a6bf1))
* **assistant:** ground policy answers with pgvector retrieval ([39c70cc](https://github.com/neil-justin/clinic-booking/commit/39c70cc4a566d4c685317a9ce3e683bb03ea5973))
* **assistant:** guard prompt injection and ungrounded replies ([5d359cb](https://github.com/neil-justin/clinic-booking/commit/5d359cb8794797ca1b77c87409d55fdcf1e607ae))
* **auth:** add patient and staff bearer authentication ([188fb19](https://github.com/neil-justin/clinic-booking/commit/188fb192fcdf6f5bb34cbd7e4b2fd949fe57c4ba))
* **health:** expose image version from health endpoint ([0371e44](https://github.com/neil-justin/clinic-booking/commit/0371e4428a44a8ac72780f79f3f4505472690e03))
* **infra:** manage live resources with terraform ([6a5fb15](https://github.com/neil-justin/clinic-booking/commit/6a5fb15956439ba38f9f1e4df6c604f3d251e6ba))
* **observability:** add local prometheus grafana and jaeger stack ([54ae203](https://github.com/neil-justin/clinic-booking/commit/54ae20342016d0da43be4ae0859fdffaa56fa988))
* **observability:** measure SLO over 13 days ([04bfaf7](https://github.com/neil-justin/clinic-booking/commit/04bfaf712f7f6e39f2f0cf6108657c2b11c6f21a))
* **observability:** validate production rules against SLO definition ([8950e23](https://github.com/neil-justin/clinic-booking/commit/8950e2315168d4a6857e8a76567f3e69c9abbfed))
* **waitlist:** fence outbox claims with leases and tokens ([1bffa1a](https://github.com/neil-justin/clinic-booking/commit/1bffa1af1413fb0ef631d6852615ff13c75052f1))
* **waitlist:** notify waitlisted patients through a transactional outbox ([043d879](https://github.com/neil-justin/clinic-booking/commit/043d8791f910ada2f5f5872bf1e6a4cd3f18e44b))
* **waitlist:** park poison outbox messages and surface lag ([a655e6d](https://github.com/neil-justin/clinic-booking/commit/a655e6dc5c496ff353972ffdd4c34b94eb496e78))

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
