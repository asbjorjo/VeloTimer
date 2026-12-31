# Change Log

All notable changes to this project will be documented in this file. See [versionize](https://github.com/versionize/versionize) for commit guidelines

## Unreleased

### Features

* **timing:** enqueue ownership change events atomically with ownership writes and deliver through a PostgreSQL transactional outbox.
* **webui:** replace administration pages with Facilities/course-layout, installation/timing-point, transponder ownership, and statistics definition management.
* **authorization:** map identity claims to explicit permission claims and enforce named policies for modules, scoped coursepoint linking, and ownership isolation.
* **timing:** allow signed-in users to register transponders and end or delete their own ownership periods; allow timing administrators to manage all ownerships.
* **api:** add validated relationship editing, cross-module dependency checks, deletion safeguards, and cache invalidation.
* **statistics:** allow administrators to mark entries invalid and restore them with an audited state change; manual invalidity remains sticky through revalidation and excluded from public results.

### Bug Fixes

* **agent:** durably accept individual events and passing rows in one AgentDb outbox transaction; deduplicate passing resends on every call, preserve ordered at-least-once retry across outages and restarts, and bound background Service Bus attempts. Concrete agents must upgrade `VeloTime.Agent` to 2.1.0-alpha.25 and still guard SDK callbacks; inspect pending/previously aborted messages in `agent.smb_outbox`.
* **webui:** stop the public statistics page from redirecting back to its previous selection, which blocked leaving the page and changing facility.
* **timing:** return transponders instead of installations from transponder queries and persist custom transponder labels.
* **facilities:** return an empty layout list for an existing facility without layouts.
* **authentication:** request the configured API-audience scope when forwarding signed-in users to protected domain APIs.

<a name="2.19.0"></a>
## [2.19.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0) (2026-12-31)

### Features

* **platform:** release VeloTimer 2.19.0 ([#626](https://www.github.com/asbjorjo/VeloTimer/issues/626)) ([6dd4796](https://www.github.com/asbjorjo/VeloTimer/commit/6dd479619f4943c4fb14164c66434550d86acc27))

<a name="2.19.0-alpha.10"></a>
## [2.19.0-alpha.10](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.10) (2026-12-31)

### Features

* **webui:** let users send bug reports from the beta banner ([#625](https://www.github.com/asbjorjo/VeloTimer/issues/625)) ([9a8c542](https://www.github.com/asbjorjo/VeloTimer/commit/9a8c5422b41ef2291aa13023e557870a53f3241f))

<a name="2.19.0-alpha.9"></a>
## [2.19.0-alpha.9](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.9) (2026-12-31)

### Features

* **webui:** follow a team effort live from trackside ([#623](https://www.github.com/asbjorjo/VeloTimer/issues/623)) ([f8bb085](https://www.github.com/asbjorjo/VeloTimer/commit/f8bb085380caf8503a2c6da9f5ec345ea616aeae))

<a name="2.19.0-alpha.8"></a>
## [2.19.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.8) (2026-12-31)

### Features

* **statistics:** show power in front and in the line of a team ([#622](https://www.github.com/asbjorjo/VeloTimer/issues/622)) ([11b2423](https://www.github.com/asbjorjo/VeloTimer/commit/11b2423f50e9e440d156dbc7d19e9b4274469644))

<a name="2.19.0-alpha.7"></a>
## [2.19.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.7) (2026-12-31)

### Features

* **export:** use the device's temperature when the track has none ([#621](https://www.github.com/asbjorjo/VeloTimer/issues/621)) ([a7c103c](https://www.github.com/asbjorjo/VeloTimer/commit/a7c103c4c42044a0270a14d8d9cd0abb41242ece))

<a name="2.19.0-alpha.6"></a>
## [2.19.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.6) (2026-12-31)

### Features

* **webui:** say who runs VeloTime on the terms page ([#620](https://www.github.com/asbjorjo/VeloTimer/issues/620)) ([03d6379](https://www.github.com/asbjorjo/VeloTimer/commit/03d6379c08cee35ffbba7354e25bb71e647cf88f))

<a name="2.19.0-alpha.5"></a>
## [2.19.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.5) (2026-12-31)

### Features

* **webui:** name team rides, follow a distance over time and download CSV ([#619](https://www.github.com/asbjorjo/VeloTimer/issues/619)) ([005fcb8](https://www.github.com/asbjorjo/VeloTimer/commit/005fcb82011789335896907a9c1686310c8238a8))

<a name="2.19.0-alpha.4"></a>
## [2.19.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.4) (2026-12-31)

### Features

* **export:** send the track's temperature and conditions to Strava ([#618](https://www.github.com/asbjorjo/VeloTimer/issues/618)) ([b43ead1](https://www.github.com/asbjorjo/VeloTimer/commit/b43ead139a7940d44f94ecb5c0879e7e3b8d11e1))

<a name="2.19.0-alpha.3"></a>
## [2.19.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.3) (2026-12-31)

### Features

* **webui:** add team target times and compare two efforts ([#617](https://www.github.com/asbjorjo/VeloTimer/issues/617)) ([65f7b28](https://www.github.com/asbjorjo/VeloTimer/commit/65f7b2839ed12ccfbc4db59528749ed276d0bd10))

<a name="2.19.0-alpha.2"></a>
## [2.19.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.2) (2026-12-31)

### Bug Fixes

* **statistics:** leave the new leader's gap out of team turns and changes ([#616](https://www.github.com/asbjorjo/VeloTimer/issues/616)) ([d60126e](https://www.github.com/asbjorjo/VeloTimer/commit/d60126e49c18443d6963077b02ac17513a061f3c))

<a name="2.19.0-alpha.1"></a>
## [2.19.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.1) (2026-12-31)

### Features

* **webui:** show riding teams their pacing, turns and gaps ([#615](https://www.github.com/asbjorjo/VeloTimer/issues/615)) ([1d8db03](https://www.github.com/asbjorjo/VeloTimer/commit/1d8db030933b8cfd4fe02443f49157f8c3bdd664))

<a name="2.19.0-alpha.0"></a>
## [2.19.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.19.0-alpha.0) (2026-12-31)

### Features

* **access:** add riding teams with invite links ([#614](https://www.github.com/asbjorjo/VeloTimer/issues/614)) ([5a4a925](https://www.github.com/asbjorjo/VeloTimer/commit/5a4a925d636811b79d692c6a6369837956d07068))

<a name="2.18.7"></a>
## [2.18.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.7) (2026-12-30)

### Bug Fixes

* **webui:** explain why a transponder registration was refused ([583f17d](https://www.github.com/asbjorjo/VeloTimer/commit/583f17d92149c51ebd1b8fd467a51b4ea206ee7f))
* **webui:** explain why a transponder registration was refused ([#612](https://www.github.com/asbjorjo/VeloTimer/issues/612)) ([d426c6f](https://www.github.com/asbjorjo/VeloTimer/commit/d426c6f223ba1809d627ddf50fe0ecc03ca041dc))

<a name="2.18.6"></a>
## [2.18.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.6) (2026-12-29)

### Bug Fixes

* **webui:** say what the derny symbol means in What's new ([9fc3d63](https://www.github.com/asbjorjo/VeloTimer/commit/9fc3d63cdd2c58cc1da7b181a49dc1f15097cc8c))
* **webui:** show the derny symbol instead of the Derny label ([44fab38](https://www.github.com/asbjorjo/VeloTimer/commit/44fab38e271c1040a12ff114be04af612a371b77))
* **webui:** show the derny symbol instead of the Derny label ([#611](https://www.github.com/asbjorjo/VeloTimer/issues/611)) ([56abbc4](https://www.github.com/asbjorjo/VeloTimer/commit/56abbc4a3579be29102456193c4e8bc0f1b6696a))

<a name="2.18.5"></a>
## [2.18.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.5) (2026-12-29)

### Bug Fixes

* **displays:** mark derny-paced times on info screens ([e14be3e](https://www.github.com/asbjorjo/VeloTimer/commit/e14be3e1af599ccaa8320fe3a61e783b711024a2))
* **displays:** mark derny-paced times on info screens ([#610](https://www.github.com/asbjorjo/VeloTimer/issues/610)) ([c0213bc](https://www.github.com/asbjorjo/VeloTimer/commit/c0213bcf93e539085c84e1a82c54b701ca51d8ca))
* **displays:** space info screen marks without flex gap ([13a2fc6](https://www.github.com/asbjorjo/VeloTimer/commit/13a2fc658e31169f9c08aa7e5b0bc8a05f8ab868))

<a name="2.18.4"></a>
## [2.18.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.4) (2026-12-29)

### Bug Fixes

* **webui:** fit long badges and the focus ring in result rows ([c92e73b](https://www.github.com/asbjorjo/VeloTimer/commit/c92e73b7ce6419a5429464cb7068fb411fce01f3))
* **webui:** keep result badges visible beside long rider names ([79d5217](https://www.github.com/asbjorjo/VeloTimer/commit/79d52175b10cd352ab8e9970aeb2a48a8bfd931b))
* **webui:** keep result badges visible beside long rider names ([#609](https://www.github.com/asbjorjo/VeloTimer/issues/609)) ([1bc7ef4](https://www.github.com/asbjorjo/VeloTimer/commit/1bc7ef49a613d43eb9169c709d36e27037736f8c))

<a name="2.18.3"></a>
## [2.18.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.3) (2026-12-29)

### Bug Fixes

* **webui:** open a challenge from anywhere on its card ([a132289](https://www.github.com/asbjorjo/VeloTimer/commit/a132289d004b325e283e1567963f366e5ba77e7d))
* **webui:** open a challenge from anywhere on its card ([#608](https://www.github.com/asbjorjo/VeloTimer/issues/608)) ([9d92a05](https://www.github.com/asbjorjo/VeloTimer/commit/9d92a050ac190d3a355371e13991b91c844e5cd8))

<a name="2.18.2"></a>
## [2.18.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.2) (2026-12-29)

### Bug Fixes

* **displays:** show the challenge ranking on Tizen 4 screens ([f97c502](https://www.github.com/asbjorjo/VeloTimer/commit/f97c502fde4caf66cc784d5fc360aa8a1ab5720d))
* **displays:** show the challenge ranking on Tizen 4 screens ([#607](https://www.github.com/asbjorjo/VeloTimer/issues/607)) ([5457649](https://www.github.com/asbjorjo/VeloTimer/commit/545764969c40cc4a01bde1eed35cc9176e8f0169))

<a name="2.18.1"></a>
## [2.18.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.1) (2026-12-28)

### Bug Fixes

* **conditions:** use track sensor readings in the admin conditions history ([ba9b150](https://www.github.com/asbjorjo/VeloTimer/commit/ba9b1500a19cc630149d0df00a76e3819d8f5d23))
* **conditions:** use track sensor readings in the admin conditions history ([#605](https://www.github.com/asbjorjo/VeloTimer/issues/605)) ([8ba7a19](https://www.github.com/asbjorjo/VeloTimer/commit/8ba7a1949bf1c436bbb3cf6bb50d39d460951594))

<a name="2.18.0"></a>
## [2.18.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.0) (2026-12-28)

### Features

* **platform:** release VeloTimer 2.18.0 ([#603](https://www.github.com/asbjorjo/VeloTimer/issues/603)) ([86baade](https://www.github.com/asbjorjo/VeloTimer/commit/86baade615999a21e01fc5e744a1856c7af70d01))

<a name="2.18.0-alpha.5"></a>
## [2.18.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.0-alpha.5) (2026-12-27)

### Features

* **challenges:** add goals for teams and copying a challenge with its teams ([#601](https://www.github.com/asbjorjo/VeloTimer/issues/601)) ([4cf64ca](https://www.github.com/asbjorjo/VeloTimer/commit/4cf64ca1e3596e8a14e15808db8a74c2d716b6a9))

<a name="2.18.0-alpha.4"></a>
## [2.18.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.0-alpha.4) (2026-12-27)

### Features

* **challenges:** add teams with invite links, rankings and trophies ([#600](https://www.github.com/asbjorjo/VeloTimer/issues/600)) ([e291b04](https://www.github.com/asbjorjo/VeloTimer/commit/e291b04147811af6ac5d861ca4a8ce350028aad9))

<a name="2.18.0-alpha.3"></a>
## [2.18.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.0-alpha.3) (2026-12-27)

### Features

* **displays:** show challenges on info screens ([#599](https://www.github.com/asbjorjo/VeloTimer/issues/599)) ([e68f789](https://www.github.com/asbjorjo/VeloTimer/commit/e68f789c1446081b890bc7acea13e5f8fb4ec364))

<a name="2.18.0-alpha.2"></a>
## [2.18.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.0-alpha.2) (2026-12-27)

### Features

* **challenges:** let riders join challenges, follow them and collect trophies ([#598](https://www.github.com/asbjorjo/VeloTimer/issues/598)) ([b3cb884](https://www.github.com/asbjorjo/VeloTimer/commit/b3cb884a5596036013f615eac016668c5b30db4e))

<a name="2.18.0-alpha.1"></a>
## [2.18.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.0-alpha.1) (2026-12-27)

### Features

* **challenges:** add challenges with standings, final results and trophies ([#597](https://www.github.com/asbjorjo/VeloTimer/issues/597)) ([a9d01e4](https://www.github.com/asbjorjo/VeloTimer/commit/a9d01e4a8074d8c5f2583a558a3daf78eafd9a8c))

<a name="2.18.0-alpha.0"></a>
## [2.18.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.18.0-alpha.0) (2026-12-27)

### Features

* **statistics:** keep periods off leaderboards with a reason ([#596](https://www.github.com/asbjorjo/VeloTimer/issues/596)) ([6cfbc99](https://www.github.com/asbjorjo/VeloTimer/commit/6cfbc994b1bb1306343b3359397b00a72a0e3d03))

<a name="2.17.0"></a>
## [2.17.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.17.0) (2026-12-26)

### Features

* **platform:** release VeloTimer 2.17.0 ([#594](https://www.github.com/asbjorjo/VeloTimer/issues/594)) ([350c4e1](https://www.github.com/asbjorjo/VeloTimer/commit/350c4e173997e779eb27ba1c9192d85a3bc4011a))

<a name="2.17.0-alpha.2"></a>
## [2.17.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.17.0-alpha.2) (2026-12-25)

### Bug Fixes

* **timing:** list dead letters when a queue is missing ([#592](https://www.github.com/asbjorjo/VeloTimer/issues/592)) ([cb1e588](https://www.github.com/asbjorjo/VeloTimer/commit/cb1e588a2b6ef2b17d321fca2cb34310e8bcae63))

<a name="2.17.0-alpha.1"></a>
## [2.17.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.17.0-alpha.1) (2026-12-25)

### Features

* **export:** save riders' lap points per track and use them for automatic Strava uploads ([#588](https://www.github.com/asbjorjo/VeloTimer/issues/588)) ([f5d9f92](https://www.github.com/asbjorjo/VeloTimer/commit/f5d9f92305dd6f3846f5016abec5a40214a2c984))
* **timing:** review dead-lettered messages in Admin ([#590](https://www.github.com/asbjorjo/VeloTimer/issues/590)) ([04fd42c](https://www.github.com/asbjorjo/VeloTimer/commit/04fd42c726e2e28efdead4796ec2f4c2683c923c))

<a name="2.17.0-alpha.0"></a>
## [2.17.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.17.0-alpha.0) (2026-12-25)

### Features

* **agent:** report passing replay availability per loop ([#587](https://www.github.com/asbjorjo/VeloTimer/issues/587)) ([09f35f5](https://www.github.com/asbjorjo/VeloTimer/commit/09f35f50162edf5edbfa3cd01500b4034e736221))
* **platform:** make the OpenAPI specifications the source of the API contracts ([#586](https://www.github.com/asbjorjo/VeloTimer/issues/586)) ([147b8ef](https://www.github.com/asbjorjo/VeloTimer/commit/147b8efec1c1a9927d92a9d73b99db7f94d5dfff))
* **statistics:** review manual decisions a recompute could not keep ([#589](https://www.github.com/asbjorjo/VeloTimer/issues/589)) ([de83d12](https://www.github.com/asbjorjo/VeloTimer/commit/de83d12aeba932c3d3f09a805c266416a267b58d))

### Bug Fixes

* **statistics:** follow up on the manual decision review findings ([#591](https://www.github.com/asbjorjo/VeloTimer/issues/591)) ([1b8a2fe](https://www.github.com/asbjorjo/VeloTimer/commit/1b8a2fe61f8ddb2bd6f075a56b5ceecabf93789c))

<a name="2.16.2"></a>
## [2.16.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.2) (2026-12-25)

### Bug Fixes

* **webui:** download framework files again when the browser stored an error ([5ba8e11](https://www.github.com/asbjorjo/VeloTimer/commit/5ba8e110bf6af54b22b873199a3e1a884fcc11cf))
* **webui:** drop the script link the StaticInput package no longer ships ([adaee18](https://www.github.com/asbjorjo/VeloTimer/commit/adaee180c77b423dcfa7d87a2dacf376a204c8f7))
* **webui:** recover from framework files stored as errors during a rollout ([#580](https://www.github.com/asbjorjo/VeloTimer/issues/580)) ([0760a13](https://www.github.com/asbjorjo/VeloTimer/commit/0760a134e9d71e594ea4958075107cbef473e647))

<a name="2.16.1"></a>
## [2.16.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.1) (2026-12-25)

### Bug Fixes

* **statistics:** keep exact result times from signed-out visitors ([0003d54](https://www.github.com/asbjorjo/VeloTimer/commit/0003d54b6762109a98df97f66769117582447384))
* **statistics:** require sign-in for results with exact times ([#578](https://www.github.com/asbjorjo/VeloTimer/issues/578)) ([c6a4bac](https://www.github.com/asbjorjo/VeloTimer/commit/c6a4bac7e583735ae1c3812cee204c8ca5b8169a))
* **statistics:** require sign-in for the all results view ([64ebb7a](https://www.github.com/asbjorjo/VeloTimer/commit/64ebb7a323c1507ecde6f082e607bf455ee191f4))
* **webui:** count signed-out visitors' Today at a facility ([546f0d0](https://www.github.com/asbjorjo/VeloTimer/commit/546f0d010ce56d91bf54f4f8479026db2ca6e371))

<a name="2.16.0"></a>
## [2.16.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0) (2026-12-25)

### Features

* **platform:** release VeloTimer 2.16.0 ([#577](https://www.github.com/asbjorjo/VeloTimer/issues/577)) ([4749ed0](https://www.github.com/asbjorjo/VeloTimer/commit/4749ed0f50c3c791977be5d8e085f8cabfb900c5))

<a name="2.16.0-alpha.8"></a>
## [2.16.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0-alpha.8) (2026-12-25)

### Features

* **webui:** limit live track map streams per address ([#575](https://www.github.com/asbjorjo/VeloTimer/issues/575)) ([6b3dc86](https://www.github.com/asbjorjo/VeloTimer/commit/6b3dc86e9513f976e81c96f23e2f837ea7f0567b))

<a name="2.16.0-alpha.7"></a>
## [2.16.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0-alpha.7) (2026-12-24)

### Features

* **webui:** limit info screens to facility networks or a secret link ([#573](https://www.github.com/asbjorjo/VeloTimer/issues/573)) ([4ae3f5b](https://www.github.com/asbjorjo/VeloTimer/commit/4ae3f5be0d2af2800dfc1e0dae66a694ad726214))

<a name="2.16.0-alpha.6"></a>
## [2.16.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0-alpha.6) (2026-12-24)

### Features

* **displays:** show speed, time and laps on the live track map ([#572](https://www.github.com/asbjorjo/VeloTimer/issues/572)) ([70601cc](https://www.github.com/asbjorjo/VeloTimer/commit/70601cc509d588f3002cbd12da7c0161e84a1be4))

<a name="2.16.0-alpha.5"></a>
## [2.16.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0-alpha.5) (2026-12-24)

### Features

* **webui:** name new riders' statistics profiles after their account ([#571](https://www.github.com/asbjorjo/VeloTimer/issues/571)) ([2c5d242](https://www.github.com/asbjorjo/VeloTimer/commit/2c5d24274b63e3d59376ad580b30f0e879aacf9f))

<a name="2.16.0-alpha.4"></a>
## [2.16.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0-alpha.4) (2026-12-23)

### Features

* **webui:** live riders on the facilities map ([#569](https://www.github.com/asbjorjo/VeloTimer/issues/569)) ([e9afc43](https://www.github.com/asbjorjo/VeloTimer/commit/e9afc4334db801bec6d7e35ddb1afa75c528d226))

<a name="2.16.0-alpha.3"></a>
## [2.16.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0-alpha.3) (2026-12-23)

### Features

* **charts:** set the live stream limit per client address ([#567](https://www.github.com/asbjorjo/VeloTimer/issues/567)) ([1ddc9bd](https://www.github.com/asbjorjo/VeloTimer/commit/1ddc9bd371a99c01d07528ddb99c5aa65b6ebc30))

<a name="2.16.0-alpha.2"></a>
## [2.16.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0-alpha.2) (2026-12-23)

### Features

* **statistics:** stream public riders on track per facility ([#563](https://www.github.com/asbjorjo/VeloTimer/issues/563)) ([eb60de9](https://www.github.com/asbjorjo/VeloTimer/commit/eb60de973f8ef8731901b53494fe726297ee83e3))
* **webui:** live track map on info screens ([#565](https://www.github.com/asbjorjo/VeloTimer/issues/565)) ([7ee4d59](https://www.github.com/asbjorjo/VeloTimer/commit/7ee4d591d5f67d05f136be9ccc8648a73519d6ca))

### Bug Fixes

* **statistics:** end a session for its owner when the transponder changes hands ([#564](https://www.github.com/asbjorjo/VeloTimer/issues/564)) ([7cf688d](https://www.github.com/asbjorjo/VeloTimer/commit/7cf688d189ae9b8274d68adcd80e0cea4b9a5836))
* **statistics:** read a new facility live feed once ([#566](https://www.github.com/asbjorjo/VeloTimer/issues/566)) ([07c9934](https://www.github.com/asbjorjo/VeloTimer/commit/07c9934f759b0f753f2c67ee41648c95c6410838))

<a name="2.16.0-alpha.1"></a>
## [2.16.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0-alpha.1) (2026-12-23)

### Features

* **webui:** show the conditions adjusted times are normalised to ([#562](https://www.github.com/asbjorjo/VeloTimer/issues/562)) ([c324410](https://www.github.com/asbjorjo/VeloTimer/commit/c3244109ecb92d06fc667d725927c5e32581b276))

### Bug Fixes

* **statistics:** keep age-group Hall of Fame on the best-time indexes ([0beb755](https://www.github.com/asbjorjo/VeloTimer/commit/0beb755db483febe4849cabe6e50606a230b33bb))
* **statistics:** keep age-group Hall of Fame on the best-time indexes ([#560](https://www.github.com/asbjorjo/VeloTimer/issues/560)) ([f58b956](https://www.github.com/asbjorjo/VeloTimer/commit/f58b95642b1dac344a670fed187cd62e5d12a51d))
* **statistics:** look up age-group bests by primary key in Hall of Fame ([bcbbdf0](https://www.github.com/asbjorjo/VeloTimer/commit/bcbbdf0b391b3bae75ada35f07b543025fbbc2d6))
* **statistics:** look up age-group bests by primary key in Hall of Fame ([#561](https://www.github.com/asbjorjo/VeloTimer/issues/561)) ([8160662](https://www.github.com/asbjorjo/VeloTimer/commit/8160662353bded538912a28bbe8e2c1862931239))

<a name="2.16.0-alpha.0"></a>
## [2.16.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.16.0-alpha.0) (2026-12-23)

### Features

* **agent:** set the atmospheric sensor interval from Admin ([#557](https://www.github.com/asbjorjo/VeloTimer/issues/557)) ([fef8e0e](https://www.github.com/asbjorjo/VeloTimer/commit/fef8e0eebb6b88267ac49d0986a8ee7f19e7d1e9))
* **timing:** add an agent type for atmospheric sensors ([#558](https://www.github.com/asbjorjo/VeloTimer/issues/558)) ([578eb70](https://www.github.com/asbjorjo/VeloTimer/commit/578eb702a32def0c21c07d8bacc26616f1e45986))

### Bug Fixes

* **timing:** count atmospheric readings as agent activity ([#556](https://www.github.com/asbjorjo/VeloTimer/issues/556)) ([a8ebe3e](https://www.github.com/asbjorjo/VeloTimer/commit/a8ebe3e5f74c7c1c47d2020e78cdb28e351c221e))

<a name="2.15.1"></a>
## [2.15.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.15.1) (2026-12-23)

### Bug Fixes

* **statistics:** keep age-group Hall of Fame on the best-time indexes ([0beb755](https://www.github.com/asbjorjo/VeloTimer/commit/0beb755db483febe4849cabe6e50606a230b33bb))
* **statistics:** keep age-group Hall of Fame on the best-time indexes ([#560](https://www.github.com/asbjorjo/VeloTimer/issues/560)) ([f58b956](https://www.github.com/asbjorjo/VeloTimer/commit/f58b95642b1dac344a670fed187cd62e5d12a51d))
* **statistics:** look up age-group bests by primary key in Hall of Fame ([bcbbdf0](https://www.github.com/asbjorjo/VeloTimer/commit/bcbbdf0b391b3bae75ada35f07b543025fbbc2d6))
* **statistics:** look up age-group bests by primary key in Hall of Fame ([#561](https://www.github.com/asbjorjo/VeloTimer/issues/561)) ([8160662](https://www.github.com/asbjorjo/VeloTimer/commit/8160662353bded538912a28bbe8e2c1862931239))

<a name="2.15.0"></a>
## [2.15.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.15.0) (2026-12-23)

### Features

* **platform:** release VeloTimer 2.15.0 ([#555](https://www.github.com/asbjorjo/VeloTimer/issues/555)) ([2435ef2](https://www.github.com/asbjorjo/VeloTimer/commit/2435ef2717ba8dca39791498c44506eff3402104))

<a name="2.15.0-alpha.1"></a>
## [2.15.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.15.0-alpha.1) (2026-12-23)

### Bug Fixes

* **statistics:** bound age-group Hall of Fame probes by time ([#554](https://www.github.com/asbjorjo/VeloTimer/issues/554)) ([43a6da5](https://www.github.com/asbjorjo/VeloTimer/commit/43a6da59dc0c8cbe3d5b6640db474df9506e14af))

<a name="2.15.0-alpha.0"></a>
## [2.15.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.15.0-alpha.0) (2026-12-23)

### Features

* **statistics:** predict race pace from past efforts and air ([#552](https://www.github.com/asbjorjo/VeloTimer/issues/552)) ([0b61f1c](https://www.github.com/asbjorjo/VeloTimer/commit/0b61f1caa193bf7efdc5645902e406b932580f79))

<a name="2.14.2-alpha.2"></a>
## [2.14.2-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.14.2-alpha.2) (2026-12-23)

### Bug Fixes

* **statistics:** store power bests per session ([#551](https://www.github.com/asbjorjo/VeloTimer/issues/551)) ([53860ce](https://www.github.com/asbjorjo/VeloTimer/commit/53860ce74ec1e9791e58522e2ef281c8e4febe42))

<a name="2.14.2-alpha.1"></a>
## [2.14.2-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.14.2-alpha.1) (2026-12-23)

### Bug Fixes

* **statistics:** store device recordings as one row each ([#550](https://www.github.com/asbjorjo/VeloTimer/issues/550)) ([7573b1a](https://www.github.com/asbjorjo/VeloTimer/commit/7573b1af0e347c320025956ca52dfaaec2d37773))

<a name="2.14.2-alpha.0"></a>
## [2.14.2-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.14.2-alpha.0) (2026-12-23)

### Bug Fixes

* **conditions:** read the density forecast and name enums in MCP results ([#549](https://www.github.com/asbjorjo/VeloTimer/issues/549)) ([3f1e74c](https://www.github.com/asbjorjo/VeloTimer/commit/3f1e74c667f294f776226db9eb938fadb1af46d3))

<a name="2.14.1"></a>
## [2.14.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.14.1) (2026-12-22)

### Bug Fixes

* **webui:** keep the page alive when a visitor leaves during sign-in renewal ([b390e4d](https://www.github.com/asbjorjo/VeloTimer/commit/b390e4db9d7a372b0c050ba8bd2b333e30c52eba))
* **webui:** keep the page alive when a visitor leaves during sign-in renewal ([#542](https://www.github.com/asbjorjo/VeloTimer/issues/542)) ([0d145a0](https://www.github.com/asbjorjo/VeloTimer/commit/0d145a033ca0c6faa839ea4fe3b45227bf7d02f6))

<a name="2.14.0"></a>
## [2.14.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.14.0) (2026-12-22)

### Features

* **platform:** release VeloTimer 2.14.0 ([#540](https://www.github.com/asbjorjo/VeloTimer/issues/540)) ([d73a826](https://www.github.com/asbjorjo/VeloTimer/commit/d73a826ed6b6888b71607478dbfefab23a691f1e))

<a name="2.14.0-alpha.3"></a>
## [2.14.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.14.0-alpha.3) (2026-12-22)

### Features

* **statistics:** CdA from steady laps on the session page ([#539](https://www.github.com/asbjorjo/VeloTimer/issues/539)) ([c742f01](https://www.github.com/asbjorjo/VeloTimer/commit/c742f016a8071438f3783f936af1585a8724a671))

<a name="2.14.0-alpha.2"></a>
## [2.14.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.14.0-alpha.2) (2026-12-22)

### Bug Fixes

* **webui:** keep settings cookies only until the browser closes ([#537](https://www.github.com/asbjorjo/VeloTimer/issues/537)) ([478307f](https://www.github.com/asbjorjo/VeloTimer/commit/478307fe5a3b3718eaeaf3317eedbab88886797c))

<a name="2.14.0-alpha.1"></a>
## [2.14.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.14.0-alpha.1) (2026-12-22)

### Features

* **statistics:** power bests, sprint power and gear ([#535](https://www.github.com/asbjorjo/VeloTimer/issues/535)) ([b2ba14a](https://www.github.com/asbjorjo/VeloTimer/commit/b2ba14a91d96005a11873a755896d8644e03774b))

<a name="2.14.0-alpha.0"></a>
## [2.14.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.14.0-alpha.0) (2026-12-22)

### Features

* **webui:** show average power in session set results ([#533](https://www.github.com/asbjorjo/VeloTimer/issues/533)) ([be8076d](https://www.github.com/asbjorjo/VeloTimer/commit/be8076ddbbe113c7edaae786adaeb1514cae5e9e))

<a name="2.13.0"></a>
## [2.13.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.13.0) (2026-12-22)

### Features

* **platform:** release VeloTimer 2.13.0 ([#530](https://www.github.com/asbjorjo/VeloTimer/issues/530)) ([9c3ba79](https://www.github.com/asbjorjo/VeloTimer/commit/9c3ba7959d21f453c375b82a5b343a2d4b4f67e4))

<a name="2.13.0-alpha.4"></a>
## [2.13.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.13.0-alpha.4) (2026-12-22)

### Features

* **webui:** make session page cards collapsible ([#529](https://www.github.com/asbjorjo/VeloTimer/issues/529)) ([25ef2ee](https://www.github.com/asbjorjo/VeloTimer/commit/25ef2eea57e92bcfd0220c81b0c389317dbc7978))

### Bug Fixes

* **ci:** keep hotfix project and chart changes in the back-merge ([#528](https://www.github.com/asbjorjo/VeloTimer/issues/528)) ([e258dfc](https://www.github.com/asbjorjo/VeloTimer/commit/e258dfc3d1c107f380b816c915329701a22a42e0))
* **deps:** restore the vulnerable package pins lost in back-merges ([#527](https://www.github.com/asbjorjo/VeloTimer/issues/527)) ([7578f50](https://www.github.com/asbjorjo/VeloTimer/commit/7578f50d0a7d7e4a389c2a1fc63f6c5b3c6bac4e))

<a name="2.13.0-alpha.3"></a>
## [2.13.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.13.0-alpha.3) (2026-12-22)

### Features

* **export:** choose which course points start a lap ([#525](https://www.github.com/asbjorjo/VeloTimer/issues/525)) ([104289d](https://www.github.com/asbjorjo/VeloTimer/commit/104289d86a7c6047525fd552102e6da080b8cead))

<a name="2.13.0-alpha.2"></a>
## [2.13.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.13.0-alpha.2) (2026-12-22)

### Features

* **export:** include device data in exported activities ([#524](https://www.github.com/asbjorjo/VeloTimer/issues/524)) ([0b810c5](https://www.github.com/asbjorjo/VeloTimer/commit/0b810c5ffe0e9b4b3052c4a157f60d740e34239d))

<a name="2.13.0-alpha.1"></a>
## [2.13.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.13.0-alpha.1) (2026-12-22)

### Features

* **statistics:** upload device recordings and line them up with passings ([#523](https://www.github.com/asbjorjo/VeloTimer/issues/523)) ([8c5f99f](https://www.github.com/asbjorjo/VeloTimer/commit/8c5f99f0e869fae57239b6192b6c2ef7ae561401))

<a name="2.13.0-alpha.0"></a>
## [2.13.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.13.0-alpha.0) (2026-12-21)

### Features

* **webui:** date installation facility changes and show the history ([#522](https://www.github.com/asbjorjo/VeloTimer/issues/522)) ([d0325a1](https://www.github.com/asbjorjo/VeloTimer/commit/d0325a12be6e29ce3f417ffc4b33ad656d8b1ff3))

### Bug Fixes

* **access:** answer 503 when a personal token cannot be checked ([#521](https://www.github.com/asbjorjo/VeloTimer/issues/521)) ([4cb99d3](https://www.github.com/asbjorjo/VeloTimer/commit/4cb99d3a62bbb203d9cd955241fb4dce02a3a56e))

<a name="2.12.0"></a>
## [2.12.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0) (2026-12-21)

### Features

* **mcp:** public endpoint without sign-in for track tools ([#517](https://www.github.com/asbjorjo/VeloTimer/issues/517)) ([be16405](https://www.github.com/asbjorjo/VeloTimer/commit/be16405f6a25f8df7b82138b72b81e04be253b7b))
* **platform:** release VeloTimer 2.12.0 ([#518](https://www.github.com/asbjorjo/VeloTimer/issues/518)) ([0c4c0bb](https://www.github.com/asbjorjo/VeloTimer/commit/0c4c0bbbae60ca10fd0ea91c79ec36b5e438d80f))

<a name="2.12.0-alpha.16"></a>
## [2.12.0-alpha.16](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.16) (2026-12-21)

### Features

* **statistics:** choose the reference conditions for adjusted results ([#515](https://www.github.com/asbjorjo/VeloTimer/issues/515)) ([97e9fa0](https://www.github.com/asbjorjo/VeloTimer/commit/97e9fa045866eb0c78cb1157871bfecb1c3762cf))

### Bug Fixes

* **webui:** remove assistant access without Keycloak 405 ([#516](https://www.github.com/asbjorjo/VeloTimer/issues/516)) ([351d57f](https://www.github.com/asbjorjo/VeloTimer/commit/351d57f58b4aa4ad7d934de0cc1cf7833c6c98e2))

<a name="2.12.0-alpha.15"></a>
## [2.12.0-alpha.15](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.15) (2026-12-21)

### Features

* **mcp:** density forecast and connected assistants (phase 4) ([#514](https://www.github.com/asbjorjo/VeloTimer/issues/514)) ([ff26d1f](https://www.github.com/asbjorjo/VeloTimer/commit/ff26d1fcd4cce9acc598c6d692c6a93d5a82b426))

<a name="2.12.0-alpha.14"></a>
## [2.12.0-alpha.14](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.14) (2026-12-21)

### Features

* **statistics:** public busy hours and conditions profile for the MCP server ([#513](https://www.github.com/asbjorjo/VeloTimer/issues/513)) ([7ff8e09](https://www.github.com/asbjorjo/VeloTimer/commit/7ff8e098a1cd8d646c52b83ecdbe8fde78310b9a))

<a name="2.12.0-alpha.13"></a>
## [2.12.0-alpha.13](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.13) (2026-12-21)

### Features

* **platform:** let AI assistants sign in to the MCP server through Keycloak ([#512](https://www.github.com/asbjorjo/VeloTimer/issues/512)) ([c889968](https://www.github.com/asbjorjo/VeloTimer/commit/c8899686570db93b34bfb48fc8d81e476fd42d50))

<a name="2.12.0-alpha.12"></a>
## [2.12.0-alpha.12](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.12) (2026-12-21)

### Features

* **platform:** add a read-only MCP server for AI assistants ([#510](https://www.github.com/asbjorjo/VeloTimer/issues/510)) ([d04e769](https://www.github.com/asbjorjo/VeloTimer/commit/d04e7698a9466577cc747f2dbc9905d3996add22))

<a name="2.12.0-alpha.11"></a>
## [2.12.0-alpha.11](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.11) (2026-12-21)

### Bug Fixes

* **webui:** keep users signed in for 30 days across browser restarts ([ac33e9c](https://www.github.com/asbjorjo/VeloTimer/commit/ac33e9c16be204bea0490f63d4459bb75fdde1f5))
* **webui:** keep users signed in for 30 days across browser restarts ([#507](https://www.github.com/asbjorjo/VeloTimer/issues/507)) ([503e978](https://www.github.com/asbjorjo/VeloTimer/commit/503e9780a757bc776310d5de53f75b9607a791b1))

<a name="2.12.0-alpha.10"></a>
## [2.12.0-alpha.10](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.10) (2026-12-21)

### Bug Fixes

* **webui:** keep users signed in for 30 days across browser restarts ([#506](https://www.github.com/asbjorjo/VeloTimer/issues/506)) ([623dc5a](https://www.github.com/asbjorjo/VeloTimer/commit/623dc5a8b9398e4c9bd1baaedbdd1180b44e3728))

<a name="2.12.0-alpha.9"></a>
## [2.12.0-alpha.9](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.9) (2026-12-20)

### Bug Fixes

* **statistics:** copy the whole conditions history every hour ([#505](https://www.github.com/asbjorjo/VeloTimer/issues/505)) ([7cc4cd8](https://www.github.com/asbjorjo/VeloTimer/commit/7cc4cd8f69548ee85a35f7e48375b6b8d5a0850c))

<a name="2.12.0-alpha.8"></a>
## [2.12.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.8) (2026-12-20)

### Features

* **conditions:** backfill MET station observations from Frost ([#502](https://www.github.com/asbjorjo/VeloTimer/issues/502)) ([7c98f08](https://www.github.com/asbjorjo/VeloTimer/commit/7c98f084594805e9fbf82bee5d7a41041c513943))

<a name="2.12.0-alpha.7"></a>
## [2.12.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.7) (2026-12-20)

### Features

* **conditions:** conditions history, facility admin view and info screen panel ([#500](https://www.github.com/asbjorjo/VeloTimer/issues/500)) ([f460fe2](https://www.github.com/asbjorjo/VeloTimer/commit/f460fe27f5c960bcc6324d0b425dc1475fd1e110))

<a name="2.12.0-alpha.6"></a>
## [2.12.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.6) (2026-12-20)

### Features

* **statistics:** results against air density (conditions phase 3) ([#501](https://www.github.com/asbjorjo/VeloTimer/issues/501)) ([769e6ed](https://www.github.com/asbjorjo/VeloTimer/commit/769e6ed2476ba74fc45f5b4fca2ab693ec9fcaff))

<a name="2.12.0-alpha.5"></a>
## [2.12.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.5) (2026-12-20)

### Features

* **conditions:** read conditions from track sensors through the agent ([#499](https://www.github.com/asbjorjo/VeloTimer/issues/499)) ([eb71fdb](https://www.github.com/asbjorjo/VeloTimer/commit/eb71fdb81da40c5cd4b627bba0b859f93aec15c5))

### Bug Fixes

* **access:** treat pod-token service clients as service accounts ([fae7082](https://www.github.com/asbjorjo/VeloTimer/commit/fae70825210b27310137e35f05b49065b17fcf99))
* **access:** treat pod-token service clients as service accounts ([#503](https://www.github.com/asbjorjo/VeloTimer/issues/503)) ([2cb5bef](https://www.github.com/asbjorjo/VeloTimer/commit/2cb5bef82e6516b5d75bd37ac332bcbd2ff0f23d))
* **access:** treat pod-token service clients as service accounts ([#504](https://www.github.com/asbjorjo/VeloTimer/issues/504)) ([ab7fa83](https://www.github.com/asbjorjo/VeloTimer/commit/ab7fa8332d836bab9dd26098a78d8f3b3d292289))

<a name="2.12.0-alpha.4"></a>
## [2.12.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.4) (2026-12-20)

### Bug Fixes

* **webui:** drop the explanation under Today's conditions title ([#498](https://www.github.com/asbjorjo/VeloTimer/issues/498)) ([993eabb](https://www.github.com/asbjorjo/VeloTimer/commit/993eabb16af2d11c8594801010e2f378543ceec2))

<a name="2.12.0-alpha.3"></a>
## [2.12.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.3) (2026-12-20)

### Features

* **conditions:** show atmospheric conditions and air density per facility ([#497](https://www.github.com/asbjorjo/VeloTimer/issues/497)) ([744f83c](https://www.github.com/asbjorjo/VeloTimer/commit/744f83c86377cb2363e80486733f432018bcb839))

<a name="2.12.0-alpha.2"></a>
## [2.12.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.2) (2026-12-20)

### Features

* **webui:** use 28 days instead of 30 for the track activity range ([#495](https://www.github.com/asbjorjo/VeloTimer/issues/495)) ([3cb372b](https://www.github.com/asbjorjo/VeloTimer/commit/3cb372b020b68416d0fece4e5ccce6af8d82e0a3))

<a name="2.12.0-alpha.1"></a>
## [2.12.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.1) (2026-12-20)

### Features

* **webui:** make the track heatmap follow the activity range and add custom dates ([#494](https://www.github.com/asbjorjo/VeloTimer/issues/494)) ([38b19cf](https://www.github.com/asbjorjo/VeloTimer/commit/38b19cf87289641216a2a8b3db3d911373cc2b53))

<a name="2.12.0-alpha.0"></a>
## [2.12.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.12.0-alpha.0) (2026-12-20)

### Features

* **displays:** show each rider's best time and laps today on latest results ([#493](https://www.github.com/asbjorjo/VeloTimer/issues/493)) ([dcc3eba](https://www.github.com/asbjorjo/VeloTimer/commit/dcc3eba5f14657ace6c3e015d8d6db961c58723a))

<a name="2.11.3"></a>
## [2.11.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.3) (2026-12-21)

### Bug Fixes

* **webui:** keep users signed in for 30 days across browser restarts ([ac33e9c](https://www.github.com/asbjorjo/VeloTimer/commit/ac33e9c16be204bea0490f63d4459bb75fdde1f5))
* **webui:** keep users signed in for 30 days across browser restarts ([#507](https://www.github.com/asbjorjo/VeloTimer/issues/507)) ([503e978](https://www.github.com/asbjorjo/VeloTimer/commit/503e9780a757bc776310d5de53f75b9607a791b1))

<a name="2.11.2"></a>
## [2.11.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.2) (2026-12-20)

### Bug Fixes

* **access:** treat pod-token service clients as service accounts ([fae7082](https://www.github.com/asbjorjo/VeloTimer/commit/fae70825210b27310137e35f05b49065b17fcf99))
* **access:** treat pod-token service clients as service accounts ([#504](https://www.github.com/asbjorjo/VeloTimer/issues/504)) ([ab7fa83](https://www.github.com/asbjorjo/VeloTimer/commit/ab7fa8332d836bab9dd26098a78d8f3b3d292289))

<a name="2.11.1"></a>
## [2.11.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.1) (2026-12-20)

### Bug Fixes

* **webui:** open the sprint breakdown from session result rows ([28f866b](https://www.github.com/asbjorjo/VeloTimer/commit/28f866bef20f68d6ee3fb23a4712d87d3a8b21d8))
* **webui:** open the sprint breakdown from session result rows ([#492](https://www.github.com/asbjorjo/VeloTimer/issues/492)) ([3d41e33](https://www.github.com/asbjorjo/VeloTimer/commit/3d41e3399afebe6b084a368f45a6a08d59c8b14e))

<a name="2.11.0"></a>
## [2.11.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0) (2026-12-19)

### Features

* **platform:** release VeloTimer 2.11.0 ([#491](https://www.github.com/asbjorjo/VeloTimer/issues/491)) ([5484297](https://www.github.com/asbjorjo/VeloTimer/commit/54842976c9a9b30cc9abaf03bd3c63d06b65b160))

<a name="2.11.0-alpha.13"></a>
## [2.11.0-alpha.13](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.13) (2026-12-19)

### Bug Fixes

* **webui:** keep session results from widening the page on phones ([#490](https://www.github.com/asbjorjo/VeloTimer/issues/490)) ([8f36f31](https://www.github.com/asbjorjo/VeloTimer/commit/8f36f31cfcbe3f95253dc4e2b834874e753c6c2e))

<a name="2.11.0-alpha.12"></a>
## [2.11.0-alpha.12](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.12) (2026-12-19)

### Features

* **webui:** open a result's drill-down by clicking its row ([#489](https://www.github.com/asbjorjo/VeloTimer/issues/489)) ([052d868](https://www.github.com/asbjorjo/VeloTimer/commit/052d8684479218e82b21a693c8b46c3063b93ff9))

<a name="2.11.0-alpha.11"></a>
## [2.11.0-alpha.11](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.11) (2026-12-19)

### Features

* **webui:** open multi results to their parts before passings ([#487](https://www.github.com/asbjorjo/VeloTimer/issues/487)) ([2dc2023](https://www.github.com/asbjorjo/VeloTimer/commit/2dc2023c946105bfb362c30724e472d380717397))

<a name="2.11.0-alpha.10"></a>
## [2.11.0-alpha.10](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.10) (2026-12-19)

### Features

* **webui:** drill down from session results to passings, samples per set ([#486](https://www.github.com/asbjorjo/VeloTimer/issues/486)) ([7234ccc](https://www.github.com/asbjorjo/VeloTimer/commit/7234ccc9ebbf48aee1d95da3179036e8f124f87f))

<a name="2.11.0-alpha.9"></a>
## [2.11.0-alpha.9](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.9) (2026-12-19)

### Bug Fixes

* **webui:** session page fails on a faster final 100 m ([#485](https://www.github.com/asbjorjo/VeloTimer/issues/485)) ([12baca8](https://www.github.com/asbjorjo/VeloTimer/commit/12baca8b775dfa695cac4dfd3e0a16026e2a7a40))

<a name="2.11.0-alpha.8"></a>
## [2.11.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.8) (2026-12-19)

### Features

* **webui:** filter My sessions by date range ([#483](https://www.github.com/asbjorjo/VeloTimer/issues/483)) ([80ef463](https://www.github.com/asbjorjo/VeloTimer/commit/80ef463dcf725615c39beb0ff011abc4c8b7c763))

### Bug Fixes

* **statistics:** sprint breakdown missing in long sessions ([#484](https://www.github.com/asbjorjo/VeloTimer/issues/484)) ([e6d096e](https://www.github.com/asbjorjo/VeloTimer/commit/e6d096e1c844c463b5cacff4bd437e49bccbf059))

<a name="2.11.0-alpha.7"></a>
## [2.11.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.7) (2026-12-19)

### Features

* **statistics:** sprint breakdown for 200 m training ([#482](https://www.github.com/asbjorjo/VeloTimer/issues/482)) ([753ccde](https://www.github.com/asbjorjo/VeloTimer/commit/753ccdeab91ad6b3d369ad805979c11984b4582e))

<a name="2.11.0-alpha.6"></a>
## [2.11.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.6) (2026-12-17)

### Bug Fixes

* **webui:** keep Results working when a facility has no statistics ([#481](https://www.github.com/asbjorjo/VeloTimer/issues/481)) ([3360d6c](https://www.github.com/asbjorjo/VeloTimer/commit/3360d6c2f1ea329c667b4b0f5c13041b75738ec5))

<a name="2.11.0-alpha.5"></a>
## [2.11.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.5) (2026-12-17)

### Features

* **webui:** output cache busy public pages in Valkey ([#480](https://www.github.com/asbjorjo/VeloTimer/issues/480)) ([1c885b8](https://www.github.com/asbjorjo/VeloTimer/commit/1c885b84fe9beff4dc13e6b6fa9d4c8b0011b164))

<a name="2.11.0-alpha.4"></a>
## [2.11.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.4) (2026-12-16)

### Bug Fixes

* **deps:** pinned Microsoft.Bcl.Cryptography at 10.0.16 ([#477](https://www.github.com/asbjorjo/VeloTimer/issues/477)) ([f6a3416](https://www.github.com/asbjorjo/VeloTimer/commit/f6a3416bb11d6ae9052f895108945d45837d788c))

<a name="2.11.0-alpha.3"></a>
## [2.11.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.3) (2026-12-16)

### Bug Fixes

* **timing:** require 5% low strength passings in the week for the low signal flag ([6bd15bf](https://www.github.com/asbjorjo/VeloTimer/commit/6bd15bf7d486be1ea9810caa68d61772be170049))
* **timing:** require 5% low strength passings in the week for the low signal flag ([#471](https://www.github.com/asbjorjo/VeloTimer/issues/471)) ([669e694](https://www.github.com/asbjorjo/VeloTimer/commit/669e694143cb4643fc37afe154da9416e9eefa54))

<a name="2.11.0-alpha.2"></a>
## [2.11.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.2) (2026-12-16)

### Bug Fixes

* **timing:** require 5% low strength passings in the week for the low signal flag ([#470](https://www.github.com/asbjorjo/VeloTimer/issues/470)) ([93c4a2c](https://www.github.com/asbjorjo/VeloTimer/commit/93c4a2c810ecf9f4e8d554e8c3b1e043c528e8c8))

<a name="2.11.0-alpha.1"></a>
## [2.11.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.1) (2026-12-16)

### Features

* **webui:** download the agent's compose files with a filled-in .env ([#465](https://www.github.com/asbjorjo/VeloTimer/issues/465)) ([91cda7e](https://www.github.com/asbjorjo/VeloTimer/commit/91cda7e6949477c9b99e22a00a6fecf0fbf0cf82))

### Bug Fixes

* **ci:** keep develop prerelease versions on hotfix back-merges ([#467](https://www.github.com/asbjorjo/VeloTimer/issues/467)) ([1e5ef44](https://www.github.com/asbjorjo/VeloTimer/commit/1e5ef44994c982914cf1a1801dcdd6e2ea178871))
* **ci:** read develop's version from a platform project in the back-merge ([7d13dfc](https://www.github.com/asbjorjo/VeloTimer/commit/7d13dfc1b72bf29fe4b4931ee70d16d8b8cf7586))
* **webui:** download a prefilled agent .env with the enrollment code ([681fe19](https://www.github.com/asbjorjo/VeloTimer/commit/681fe196402829d644757f6676a340c75ed833d5))
* **webui:** download a prefilled agent .env with the enrollment code ([#464](https://www.github.com/asbjorjo/VeloTimer/issues/464)) ([72d80b1](https://www.github.com/asbjorjo/VeloTimer/commit/72d80b1a6314b7ad84cc100dec7dc3dbb7b014b3))
* **webui:** download the agent's compose files with a filled-in .env ([fc91f60](https://www.github.com/asbjorjo/VeloTimer/commit/fc91f60ab3e630a1cd9bb5b52bcbc660f1f5d98f))
* **webui:** download the agent's compose files with a filled-in .env ([#466](https://www.github.com/asbjorjo/VeloTimer/issues/466)) ([ea100e4](https://www.github.com/asbjorjo/VeloTimer/commit/ea100e4a34dc9f29975634b91d34273aad944964))
* **webui:** render the agent download buttons without crashing ([63eb6d3](https://www.github.com/asbjorjo/VeloTimer/commit/63eb6d3af19387a6f07d83bb42f703424b0df6ea))
* **webui:** render the agent download buttons without crashing ([#468](https://www.github.com/asbjorjo/VeloTimer/issues/468)) ([d08ca8d](https://www.github.com/asbjorjo/VeloTimer/commit/d08ca8dc6346d7e8d36a112bfa9cf3f712330b90))
* **webui:** render the agent download buttons without crashing ([#469](https://www.github.com/asbjorjo/VeloTimer/issues/469)) ([3d40ed0](https://www.github.com/asbjorjo/VeloTimer/commit/3d40ed08b1d30eefae857486c1fad2fdb4bffa22))

<a name="2.11.0-alpha.0"></a>
## [2.11.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.11.0-alpha.0) (2026-12-16)

### Features

* **webui:** download a prefilled agent .env with the enrollment code ([#463](https://www.github.com/asbjorjo/VeloTimer/issues/463)) ([d035cf6](https://www.github.com/asbjorjo/VeloTimer/commit/d035cf690aff5f64ddd350b97e19c2b359a02bf1))

<a name="2.10.5"></a>
## [2.10.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.10.5) (2026-12-16)

### Bug Fixes

* **deps:** pinned Microsoft.Bcl.Cryptography at 10.0.16 ([#477](https://www.github.com/asbjorjo/VeloTimer/issues/477)) ([f6a3416](https://www.github.com/asbjorjo/VeloTimer/commit/f6a3416bb11d6ae9052f895108945d45837d788c))

<a name="2.10.4"></a>
## [2.10.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.10.4) (2026-12-16)

### Bug Fixes

* **timing:** require 5% low strength passings in the week for the low signal flag ([6bd15bf](https://www.github.com/asbjorjo/VeloTimer/commit/6bd15bf7d486be1ea9810caa68d61772be170049))
* **timing:** require 5% low strength passings in the week for the low signal flag ([#471](https://www.github.com/asbjorjo/VeloTimer/issues/471)) ([669e694](https://www.github.com/asbjorjo/VeloTimer/commit/669e694143cb4643fc37afe154da9416e9eefa54))

<a name="2.10.3"></a>
## [2.10.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.10.3) (2026-12-16)

### Bug Fixes

* **ci:** read develop's version from a platform project in the back-merge ([7d13dfc](https://www.github.com/asbjorjo/VeloTimer/commit/7d13dfc1b72bf29fe4b4931ee70d16d8b8cf7586))
* **webui:** render the agent download buttons without crashing ([63eb6d3](https://www.github.com/asbjorjo/VeloTimer/commit/63eb6d3af19387a6f07d83bb42f703424b0df6ea))
* **webui:** render the agent download buttons without crashing ([#468](https://www.github.com/asbjorjo/VeloTimer/issues/468)) ([d08ca8d](https://www.github.com/asbjorjo/VeloTimer/commit/d08ca8dc6346d7e8d36a112bfa9cf3f712330b90))

<a name="2.10.2"></a>
## [2.10.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.10.2) (2026-12-16)

### Bug Fixes

* **webui:** download the agent's compose files with a filled-in .env ([fc91f60](https://www.github.com/asbjorjo/VeloTimer/commit/fc91f60ab3e630a1cd9bb5b52bcbc660f1f5d98f))
* **webui:** download the agent's compose files with a filled-in .env ([#466](https://www.github.com/asbjorjo/VeloTimer/issues/466)) ([ea100e4](https://www.github.com/asbjorjo/VeloTimer/commit/ea100e4a34dc9f29975634b91d34273aad944964))

<a name="2.10.1"></a>
## [2.10.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.10.1) (2026-12-16)

### Bug Fixes

* **webui:** download a prefilled agent .env with the enrollment code ([681fe19](https://www.github.com/asbjorjo/VeloTimer/commit/681fe196402829d644757f6676a340c75ed833d5))
* **webui:** download a prefilled agent .env with the enrollment code ([#464](https://www.github.com/asbjorjo/VeloTimer/issues/464)) ([72d80b1](https://www.github.com/asbjorjo/VeloTimer/commit/72d80b1a6314b7ad84cc100dec7dc3dbb7b014b3))

<a name="2.10.0"></a>
## [2.10.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.10.0) (2026-12-15)

### Features

* **platform:** release VeloTimer 2.10.0 ([#462](https://www.github.com/asbjorjo/VeloTimer/issues/462)) ([4f34b65](https://www.github.com/asbjorjo/VeloTimer/commit/4f34b657bed9e0de57bf86110eb719d5866dbd1a))

<a name="2.10.0-alpha.2"></a>
## [2.10.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.10.0-alpha.2) (2026-12-15)

### Features

* **timing:** pull-only agent image logins per installation ([#461](https://www.github.com/asbjorjo/VeloTimer/issues/461)) ([bef9ad2](https://www.github.com/asbjorjo/VeloTimer/commit/bef9ad2a0501b200d1a49a30086f5158fed96ead))

<a name="2.10.0-alpha.1"></a>
## [2.10.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.10.0-alpha.1) (2026-12-15)

### Bug Fixes

* **statistics:** find the lap item by distance mode, not by its name ([#460](https://www.github.com/asbjorjo/VeloTimer/issues/460)) ([6f2ec88](https://www.github.com/asbjorjo/VeloTimer/commit/6f2ec881ecb1cab575e870f69b55c417d3128881))

<a name="2.10.0-alpha.0"></a>
## [2.10.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.10.0-alpha.0) (2026-12-14)

### Features

* **export:** send sessions to Strava automatically when they close ([#459](https://www.github.com/asbjorjo/VeloTimer/issues/459)) ([074fee1](https://www.github.com/asbjorjo/VeloTimer/commit/074fee1433646e2a85b12d6afc3286c2557b20d8))

<a name="2.9.1"></a>
## [2.9.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.1) (2026-12-14)

### Bug Fixes

* **webui:** connect Blazor circuits over WebSockets without negotiation ([f8e07b9](https://www.github.com/asbjorjo/VeloTimer/commit/f8e07b909e0f2f3ad0aed77eabcaf7a218a9883e))
* **webui:** connect Blazor circuits over WebSockets without negotiation ([#458](https://www.github.com/asbjorjo/VeloTimer/issues/458)) ([68d9005](https://www.github.com/asbjorjo/VeloTimer/commit/68d9005ec2303620e9fb6d0a9151c645cac6ee32))

<a name="2.9.0"></a>
## [2.9.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0) (2026-12-14)

### Features

* **platform:** release VeloTimer 2.9.0 ([#457](https://www.github.com/asbjorjo/VeloTimer/issues/457)) ([0b51c79](https://www.github.com/asbjorjo/VeloTimer/commit/0b51c7968ca06fedf825c3035a96dd19dc251cca))

<a name="2.9.0-alpha.13"></a>
## [2.9.0-alpha.13](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.13) (2026-12-14)

### Bug Fixes

* **webui:** skip user token lookup for anonymous backend calls ([#455](https://www.github.com/asbjorjo/VeloTimer/issues/455)) ([db50ae7](https://www.github.com/asbjorjo/VeloTimer/commit/db50ae726aedafaf300013ed3d68dfdcf02c4eea))

<a name="2.9.0-alpha.12"></a>
## [2.9.0-alpha.12](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.12) (2026-12-14)

### Features

* **export:** offer to connect Strava on the session page ([#454](https://www.github.com/asbjorjo/VeloTimer/issues/454)) ([de989b1](https://www.github.com/asbjorjo/VeloTimer/commit/de989b16624f3036870c46e55f76ae1e0866a309))

<a name="2.9.0-alpha.11"></a>
## [2.9.0-alpha.11](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.11) (2026-12-14)

### Features

* **export:** place exported sessions on the layout's map outline ([#451](https://www.github.com/asbjorjo/VeloTimer/issues/451)) ([9689238](https://www.github.com/asbjorjo/VeloTimer/commit/96892386ec7c00d785cf3fe9797e2d14a605a6a8))
* **webui:** show facilities and their tracks on a public map ([#453](https://www.github.com/asbjorjo/VeloTimer/issues/453)) ([9da2bfa](https://www.github.com/asbjorjo/VeloTimer/commit/9da2bfae09542dda408628ec63985d4de1eef4e5))

<a name="2.9.0-alpha.10"></a>
## [2.9.0-alpha.10](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.10) (2026-12-14)

### Features

* **export:** let riders send a session to Strava again ([#452](https://www.github.com/asbjorjo/VeloTimer/issues/452)) ([a3ca6b0](https://www.github.com/asbjorjo/VeloTimer/commit/a3ca6b0aa5202499918262ef1d1af83a7446ef63))

<a name="2.9.0-alpha.9"></a>
## [2.9.0-alpha.9](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.9) (2026-12-14)

### Features

* **webui:** place track layouts and facilities on a map in admin ([#450](https://www.github.com/asbjorjo/VeloTimer/issues/450)) ([dfdd77c](https://www.github.com/asbjorjo/VeloTimer/commit/dfdd77c0cb3e2119129393537858d425e64315b0))

<a name="2.9.0-alpha.8"></a>
## [2.9.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.8) (2026-12-14)

### Features

* **facilities:** store layout outlines and facility pins with PostGIS ([#449](https://www.github.com/asbjorjo/VeloTimer/issues/449)) ([df08f09](https://www.github.com/asbjorjo/VeloTimer/commit/df08f098dde8d9c0f2460b218bf5724753a22125))

<a name="2.9.0-alpha.7"></a>
## [2.9.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.7) (2026-12-13)

### Features

* **export:** create the Strava push subscription in the owning environment ([#447](https://www.github.com/asbjorjo/VeloTimer/issues/447)) ([2753aef](https://www.github.com/asbjorjo/VeloTimer/commit/2753aeff39cb3e38ff1429c3df358bea2a55f8a2))

<a name="2.9.0-alpha.6"></a>
## [2.9.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.6) (2026-12-13)

### Features

* **platform:** send riding sessions to Strava ([#243](https://www.github.com/asbjorjo/VeloTimer/issues/243)) ([964077e](https://www.github.com/asbjorjo/VeloTimer/commit/964077ed002783cad39d748539ce56d173eb25a0))

<a name="2.9.0-alpha.5"></a>
## [2.9.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.5) (2026-12-13)

### Features

* **platform:** let one Keycloak client serve a pod's Azure and API tokens ([#446](https://www.github.com/asbjorjo/VeloTimer/issues/446)) ([131c734](https://www.github.com/asbjorjo/VeloTimer/commit/131c734106f92250b52ef3fec12569372985e6bc))

<a name="2.9.0-alpha.4"></a>
## [2.9.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.4) (2026-12-13)

### Features

* **platform:** Keycloak service clients authenticate with the pod's service account token ([#445](https://www.github.com/asbjorjo/VeloTimer/issues/445)) ([6071ac5](https://www.github.com/asbjorjo/VeloTimer/commit/6071ac5b86a07e904563746df535323afbca34de))

<a name="2.9.0-alpha.3"></a>
## [2.9.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.3) (2026-12-13)

### Features

* **messaging:** Azure identity for Timing, Facilities API and the topology job ([#444](https://www.github.com/asbjorjo/VeloTimer/issues/444)) ([67f7f2f](https://www.github.com/asbjorjo/VeloTimer/commit/67f7f2f3e56f0a642dbef0d8e18940ca3d37dc03))

<a name="2.9.0-alpha.2"></a>
## [2.9.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.2) (2026-12-13)

### Features

* **messaging:** reach Service Bus with a Keycloak-brokered Azure identity ([#443](https://www.github.com/asbjorjo/VeloTimer/issues/443)) ([9852697](https://www.github.com/asbjorjo/VeloTimer/commit/98526978f4886b167910e91e65904372ed9030a0))

<a name="2.9.0-alpha.1"></a>
## [2.9.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.1) (2026-12-13)

### Features

* **agent:** support lists of records in agent settings ([#441](https://www.github.com/asbjorjo/VeloTimer/issues/441)) ([ca3f7e9](https://www.github.com/asbjorjo/VeloTimer/commit/ca3f7e9d2837942fe1712a0dc9d32ad284940a72))

<a name="2.9.0-alpha.0"></a>
## [2.9.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.9.0-alpha.0) (2026-12-13)

### Features

* **agent:** remove the legacy v1 migration agent ([#442](https://www.github.com/asbjorjo/VeloTimer/issues/442)) ([599a224](https://www.github.com/asbjorjo/VeloTimer/commit/599a22481f211c4253af5bb73323e01872855823))

<a name="2.8.0"></a>
## [2.8.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.8.0) (2026-12-12)

### Features

* **platform:** release VeloTimer 2.8.0 ([#439](https://www.github.com/asbjorjo/VeloTimer/issues/439)) ([2bf787f](https://www.github.com/asbjorjo/VeloTimer/commit/2bf787f6dcbec7c15b4de7e778a6be132ac7a0b3))

<a name="2.8.0-alpha.7"></a>
## [2.8.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.8.0-alpha.7) (2026-12-12)

### Features

* **agent:** cut agents over to remote configuration (agent ID and code only) ([#438](https://www.github.com/asbjorjo/VeloTimer/issues/438)) ([a28a7e9](https://www.github.com/asbjorjo/VeloTimer/commit/a28a7e95b92b60d470f1834b879df7ee43d213ef))

<a name="2.8.0-alpha.6"></a>
## [2.8.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.8.0-alpha.6) (2026-12-12)

### Features

* **webui:** edit agent settings in Admin with history and restore ([#437](https://www.github.com/asbjorjo/VeloTimer/issues/437)) ([e2e41d2](https://www.github.com/asbjorjo/VeloTimer/commit/e2e41d2821e0b1b39d55a3cd5c1d6bedbc7f34d0))

<a name="2.8.0-alpha.5"></a>
## [2.8.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.8.0-alpha.5) (2026-12-12)

### Features

* **agent:** take settings from the platform ([#436](https://www.github.com/asbjorjo/VeloTimer/issues/436)) ([edba495](https://www.github.com/asbjorjo/VeloTimer/commit/edba495f00a338b1020e39122e104d3de6a62c3e))

<a name="2.8.0-alpha.4"></a>
## [2.8.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.8.0-alpha.4) (2026-12-12)

### Features

* **timing:** store and serve remote agent configuration ([#434](https://www.github.com/asbjorjo/VeloTimer/issues/434)) ([8a9907c](https://www.github.com/asbjorjo/VeloTimer/commit/8a9907cd0896053d1444c4b925334b0af0be4a17))

<a name="2.8.0-alpha.3"></a>
## [2.8.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.8.0-alpha.3) (2026-12-12)

### Bug Fixes

* **agent:** force-fetch tags in the release claim step ([#433](https://www.github.com/asbjorjo/VeloTimer/issues/433)) ([ea09bcb](https://www.github.com/asbjorjo/VeloTimer/commit/ea09bcb31a81d6f9e0e87098ec011967a2499a4a))

<a name="2.8.0-alpha.2"></a>
## [2.8.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.8.0-alpha.2) (2026-12-12)

### Bug Fixes

* **agent:** commit the legacy chart tag in agent releases ([#432](https://www.github.com/asbjorjo/VeloTimer/issues/432)) ([8dac9ea](https://www.github.com/asbjorjo/VeloTimer/commit/8dac9eae3a54ec8a89d4df8e9a321b0a017f5c6f))

<a name="2.8.0-alpha.1"></a>
## [2.8.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.8.0-alpha.1) (2026-12-12)

### Features

* **agent:** release the agents on their own train ([#430](https://www.github.com/asbjorjo/VeloTimer/issues/430)) ([d0f2889](https://www.github.com/asbjorjo/VeloTimer/commit/d0f2889ba045cf332af1af6a590365d580b67d8b))

### Bug Fixes

* **statistics:** let riders edit their statistics display name ([d3a3a9b](https://www.github.com/asbjorjo/VeloTimer/commit/d3a3a9bf08a9a58e912a7cb2e9f5c91f1f925035))
* **statistics:** let riders edit their statistics display name ([#429](https://www.github.com/asbjorjo/VeloTimer/issues/429)) ([b77433e](https://www.github.com/asbjorjo/VeloTimer/commit/b77433e70cba89d25e8edbd511ca2517bbf7028b))

<a name="2.8.0-alpha.0"></a>
## [2.8.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.8.0-alpha.0) (2026-12-11)

### Features

* **statistics:** let riders edit their statistics display name ([#428](https://www.github.com/asbjorjo/VeloTimer/issues/428)) ([3b35f99](https://www.github.com/asbjorjo/VeloTimer/commit/3b35f9935a2aaf7f0a114602f4823269c7c7aefe))

<a name="2.7.1"></a>
## [2.7.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.1) (2026-12-11)

### Bug Fixes

* **statistics:** let riders edit their statistics display name ([d3a3a9b](https://www.github.com/asbjorjo/VeloTimer/commit/d3a3a9bf08a9a58e912a7cb2e9f5c91f1f925035))
* **statistics:** let riders edit their statistics display name ([#429](https://www.github.com/asbjorjo/VeloTimer/issues/429)) ([b77433e](https://www.github.com/asbjorjo/VeloTimer/commit/b77433e70cba89d25e8edbd511ca2517bbf7028b))

<a name="2.7.0"></a>
## [2.7.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0) (2026-12-11)

### Features

* **platform:** release VeloTimer 2.7.0 ([#426](https://www.github.com/asbjorjo/VeloTimer/issues/426)) ([8d34b4e](https://www.github.com/asbjorjo/VeloTimer/commit/8d34b4e96359cfc03b6a47d182e165aee7779bac))

<a name="2.7.0-alpha.12"></a>
## [2.7.0-alpha.12](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.12) (2026-12-11)

### Bug Fixes

* **displays:** show intermediate times before the final time ([#427](https://www.github.com/asbjorjo/VeloTimer/issues/427)) ([3cc2d5c](https://www.github.com/asbjorjo/VeloTimer/commit/3cc2d5ce0e6d81e57a5f05d66f7abc693fbdf238))

<a name="2.7.0-alpha.11"></a>
## [2.7.0-alpha.11](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.11) (2026-12-11)

### Features

* **displays:** birthday cakes and the day's best on info screens ([#425](https://www.github.com/asbjorjo/VeloTimer/issues/425)) ([692529e](https://www.github.com/asbjorjo/VeloTimer/commit/692529e0409f369177de528777fcd591c7c8ea75))

<a name="2.7.0-alpha.10"></a>
## [2.7.0-alpha.10](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.10) (2026-12-11)

### Features

* **facilities:** add facility opening date for official statistics ([#423](https://www.github.com/asbjorjo/VeloTimer/issues/423)) ([956fd03](https://www.github.com/asbjorjo/VeloTimer/commit/956fd031c2d3d7881787b74439570a7de258fdab))
* **statistics:** show intermediate times for statistics items ([#424](https://www.github.com/asbjorjo/VeloTimer/issues/424)) ([94527a8](https://www.github.com/asbjorjo/VeloTimer/commit/94527a85f12a9c4c570da0cd72592a20970c849d))

<a name="2.7.0-alpha.9"></a>
## [2.7.0-alpha.9](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.9) (2026-12-11)

### Bug Fixes

* **agent:** quiet third-party logging by default ([#422](https://www.github.com/asbjorjo/VeloTimer/issues/422)) ([7c953fc](https://www.github.com/asbjorjo/VeloTimer/commit/7c953fc13210f465126c93705f38ca641ba76452))

<a name="2.7.0-alpha.8"></a>
## [2.7.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.8) (2026-12-11)

### Bug Fixes

* **platform:** link the sign-in brand home when the WebUI uses PAR ([#421](https://www.github.com/asbjorjo/VeloTimer/issues/421)) ([9b0db47](https://www.github.com/asbjorjo/VeloTimer/commit/9b0db47911320fc23569c05c1d65428ead4c5ee9))

<a name="2.7.0-alpha.7"></a>
## [2.7.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.7) (2026-12-11)

### Features

* **platform:** link the sign-in brand home and show the Strava logo ([#420](https://www.github.com/asbjorjo/VeloTimer/issues/420)) ([8365549](https://www.github.com/asbjorjo/VeloTimer/commit/83655496f98d1de6a35dd4e2b3b7f80d7066ff86))

<a name="2.7.0-alpha.6"></a>
## [2.7.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.6) (2026-12-11)

### Features

* **platform:** style the Keycloak sign-in pages as VeloTime ([#419](https://www.github.com/asbjorjo/VeloTimer/issues/419)) ([4363bbc](https://www.github.com/asbjorjo/VeloTimer/commit/4363bbc55479fcfe184a39a2823b9ef9ac5da992))

<a name="2.7.0-alpha.5"></a>
## [2.7.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.5) (2026-12-10)

### Bug Fixes

* **charts:** keep replicas on separate nodes and leave failed nodes after 30 s ([#418](https://www.github.com/asbjorjo/VeloTimer/issues/418)) ([e98d16e](https://www.github.com/asbjorjo/VeloTimer/commit/e98d16e92ac5bdc16238bb5c58a50d761a16f052))
* **webui:** stop hidden chart tables widening phone overviews ([b494482](https://www.github.com/asbjorjo/VeloTimer/commit/b494482fcb6fefd99949efb438d27834813795c0))
* **webui:** stop hidden chart tables widening phone overviews ([#417](https://www.github.com/asbjorjo/VeloTimer/issues/417)) ([5451154](https://www.github.com/asbjorjo/VeloTimer/commit/5451154c0645708b1e5846446688f9568280caf7))

<a name="2.7.0-alpha.4"></a>
## [2.7.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.4) (2026-12-10)

### Bug Fixes

* **charts:** make the legacy users migration job opt-in ([559e27e](https://www.github.com/asbjorjo/VeloTimer/commit/559e27ea411b0b69ec060a952c6999deeb937422))
* **charts:** make the legacy users migration job opt-in ([#415](https://www.github.com/asbjorjo/VeloTimer/issues/415)) ([dcc22ef](https://www.github.com/asbjorjo/VeloTimer/commit/dcc22efda4f42a067b59bd48d31ed352be047745))
* **webui:** stop hidden chart tables widening phone overviews ([#416](https://www.github.com/asbjorjo/VeloTimer/issues/416)) ([be54adc](https://www.github.com/asbjorjo/VeloTimer/commit/be54adca14c6eaac541989c4b328b2dd40bfa74c))

<a name="2.7.0-alpha.3"></a>
## [2.7.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.3) (2026-12-10)

### Bug Fixes

* **displays:** shorten info screen addresses to /d/{slug} and /d/{slug}/b ([209f2c0](https://www.github.com/asbjorjo/VeloTimer/commit/209f2c0e2fccfeeb375b0fde407416ec394e7457))
* **displays:** shorten info screen addresses to /d/{slug} and /d/{slug}/b ([#411](https://www.github.com/asbjorjo/VeloTimer/issues/411)) ([f3533b0](https://www.github.com/asbjorjo/VeloTimer/commit/f3533b05450a59a7b2c039c5b1fffe32e9981781))
* **statistics:** let riders set their profile public or private ([b14c22e](https://www.github.com/asbjorjo/VeloTimer/commit/b14c22e585ace5d5ba2a68937bc2c464f26840cb))
* **statistics:** let riders set their profile public or private ([#413](https://www.github.com/asbjorjo/VeloTimer/issues/413)) ([f53a5a6](https://www.github.com/asbjorjo/VeloTimer/commit/f53a5a65acd0dbd3494d3fae92defa1ceceb0090))
* **statistics:** let riders set their profile public or private ([#414](https://www.github.com/asbjorjo/VeloTimer/issues/414)) ([31c1b99](https://www.github.com/asbjorjo/VeloTimer/commit/31c1b996b269c4f29eec679f3a18285d1281431a))
* **statistics:** track system recomputes as jobs ([539d700](https://www.github.com/asbjorjo/VeloTimer/commit/539d7002ee2f1652b853c923b372000581bd9f53))
* **statistics:** track system recomputes as jobs ([#412](https://www.github.com/asbjorjo/VeloTimer/issues/412)) ([aef7168](https://www.github.com/asbjorjo/VeloTimer/commit/aef716815720c81a05b5d91f75566ef6d45496cd))

<a name="2.7.0-alpha.2"></a>
## [2.7.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.2) (2026-12-10)

### Features

* **displays:** shorten info screen addresses to /d/{slug} and /d/{slug}/b ([#410](https://www.github.com/asbjorjo/VeloTimer/issues/410)) ([7bf1fa7](https://www.github.com/asbjorjo/VeloTimer/commit/7bf1fa75ebeaee7bf43e4e0ea1f09f526bba5cde))

<a name="2.7.0-alpha.1"></a>
## [2.7.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.1) (2026-12-10)

### Features

* **statistics:** track system recomputes as jobs ([#409](https://www.github.com/asbjorjo/VeloTimer/issues/409)) ([0350dd4](https://www.github.com/asbjorjo/VeloTimer/commit/0350dd49a8fbd7a83e9879fd6f777ce64ab2faa1))

### Bug Fixes

* **deps:** bump Microsoft.Bcl.Cryptography to 10.0.16 and Mvc.Core to 2.3.15 ([af49a1a](https://www.github.com/asbjorjo/VeloTimer/commit/af49a1abb1f3ab96503dce0e0d21715d6ad0fd9a))
* **deps:** pin Microsoft.Extensions.Validation to 10.0.16 ([adbaa86](https://www.github.com/asbjorjo/VeloTimer/commit/adbaa86f0eb798c31bbcbbacde21ce08e62e6885))
* **statistics:** store riders' date of birth instead of birth year ([ed6573a](https://www.github.com/asbjorjo/VeloTimer/commit/ed6573abcec73b7928928ad564719ae7c07bf7af))
* **statistics:** store riders' date of birth instead of birth year ([#408](https://www.github.com/asbjorjo/VeloTimer/issues/408)) ([253d298](https://www.github.com/asbjorjo/VeloTimer/commit/253d298f419adfa6029f4a10c6bc6cd534fde246))

<a name="2.7.0-alpha.0"></a>
## [2.7.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.7.0-alpha.0) (2026-12-10)

### Features

* **statistics:** store riders' date of birth instead of birth year ([#407](https://www.github.com/asbjorjo/VeloTimer/issues/407)) ([7ee8b36](https://www.github.com/asbjorjo/VeloTimer/commit/7ee8b3619cd20293649532f42660a0af4a80ceef))

<a name="2.6.6"></a>
## [2.6.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.6) (2026-12-10)

### Bug Fixes

* **webui:** stop hidden chart tables widening phone overviews ([b494482](https://www.github.com/asbjorjo/VeloTimer/commit/b494482fcb6fefd99949efb438d27834813795c0))
* **webui:** stop hidden chart tables widening phone overviews ([#417](https://www.github.com/asbjorjo/VeloTimer/issues/417)) ([5451154](https://www.github.com/asbjorjo/VeloTimer/commit/5451154c0645708b1e5846446688f9568280caf7))

<a name="2.6.5"></a>
## [2.6.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.5) (2026-12-10)

### Bug Fixes

* **charts:** make the legacy users migration job opt-in ([559e27e](https://www.github.com/asbjorjo/VeloTimer/commit/559e27ea411b0b69ec060a952c6999deeb937422))
* **charts:** make the legacy users migration job opt-in ([#415](https://www.github.com/asbjorjo/VeloTimer/issues/415)) ([dcc22ef](https://www.github.com/asbjorjo/VeloTimer/commit/dcc22efda4f42a067b59bd48d31ed352be047745))

<a name="2.6.4"></a>
## [2.6.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.4) (2026-12-10)

### Bug Fixes

* **statistics:** let riders set their profile public or private ([b14c22e](https://www.github.com/asbjorjo/VeloTimer/commit/b14c22e585ace5d5ba2a68937bc2c464f26840cb))
* **statistics:** let riders set their profile public or private ([#414](https://www.github.com/asbjorjo/VeloTimer/issues/414)) ([31c1b99](https://www.github.com/asbjorjo/VeloTimer/commit/31c1b996b269c4f29eec679f3a18285d1281431a))

<a name="2.6.3"></a>
## [2.6.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.3) (2026-12-10)

### Bug Fixes

* **statistics:** track system recomputes as jobs ([539d700](https://www.github.com/asbjorjo/VeloTimer/commit/539d7002ee2f1652b853c923b372000581bd9f53))
* **statistics:** track system recomputes as jobs ([#412](https://www.github.com/asbjorjo/VeloTimer/issues/412)) ([aef7168](https://www.github.com/asbjorjo/VeloTimer/commit/aef716815720c81a05b5d91f75566ef6d45496cd))

<a name="2.6.2"></a>
## [2.6.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.2) (2026-12-10)

### Bug Fixes

* **displays:** shorten info screen addresses to /d/{slug} and /d/{slug}/b ([209f2c0](https://www.github.com/asbjorjo/VeloTimer/commit/209f2c0e2fccfeeb375b0fde407416ec394e7457))
* **displays:** shorten info screen addresses to /d/{slug} and /d/{slug}/b ([#411](https://www.github.com/asbjorjo/VeloTimer/issues/411)) ([f3533b0](https://www.github.com/asbjorjo/VeloTimer/commit/f3533b05450a59a7b2c039c5b1fffe32e9981781))

<a name="2.6.1"></a>
## [2.6.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.1) (2026-12-10)

### Bug Fixes

* **deps:** bump Microsoft.Bcl.Cryptography to 10.0.16 and Mvc.Core to 2.3.15 ([af49a1a](https://www.github.com/asbjorjo/VeloTimer/commit/af49a1abb1f3ab96503dce0e0d21715d6ad0fd9a))
* **deps:** pin Microsoft.Extensions.Validation to 10.0.16 ([adbaa86](https://www.github.com/asbjorjo/VeloTimer/commit/adbaa86f0eb798c31bbcbbacde21ce08e62e6885))
* **statistics:** store riders' date of birth instead of birth year ([ed6573a](https://www.github.com/asbjorjo/VeloTimer/commit/ed6573abcec73b7928928ad564719ae7c07bf7af))
* **statistics:** store riders' date of birth instead of birth year ([#408](https://www.github.com/asbjorjo/VeloTimer/issues/408)) ([253d298](https://www.github.com/asbjorjo/VeloTimer/commit/253d298f419adfa6029f4a10c6bc6cd534fde246))

<a name="2.6.0"></a>
## [2.6.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0) (2026-12-10)

### Features

* **platform:** release VeloTimer 2.6.0 ([#404](https://www.github.com/asbjorjo/VeloTimer/issues/404)) ([a3e7e4f](https://www.github.com/asbjorjo/VeloTimer/commit/a3e7e4f5d6e55c52f376826f821149de83943381))

<a name="2.6.0-alpha.12"></a>
## [2.6.0-alpha.12](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.12) (2026-12-10)

### Features

* **agent:** send service.version with agent telemetry ([#403](https://www.github.com/asbjorjo/VeloTimer/issues/403)) ([31d4f9c](https://www.github.com/asbjorjo/VeloTimer/commit/31d4f9c49d0dd970e80261836289156aeec430f9))

<a name="2.6.0-alpha.11"></a>
## [2.6.0-alpha.11](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.11) (2026-12-10)

### Features

* **webui:** share the admin facility choice and tab the Statistics pages ([#402](https://www.github.com/asbjorjo/VeloTimer/issues/402)) ([88ca3e0](https://www.github.com/asbjorjo/VeloTimer/commit/88ca3e015b57e856691bd0987c408015de56d668))

<a name="2.6.0-alpha.10"></a>
## [2.6.0-alpha.10](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.10) (2026-12-10)

### Features

* **webui:** add the coaching area under /coach ([#401](https://www.github.com/asbjorjo/VeloTimer/issues/401)) ([9a3e6bd](https://www.github.com/asbjorjo/VeloTimer/commit/9a3e6bd17a41b16ed49b98c4c8b7feee4f96d3c0))

<a name="2.6.0-alpha.9"></a>
## [2.6.0-alpha.9](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.9) (2026-12-10)

### Features

* **webui:** move rider pages under /me with redirects from old paths ([#399](https://www.github.com/asbjorjo/VeloTimer/issues/399)) ([12d9d52](https://www.github.com/asbjorjo/VeloTimer/commit/12d9d52babd402fadbd8162352865e6b85ad670d))

<a name="2.6.0-alpha.8"></a>
## [2.6.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.8) (2026-12-10)

### Features

* **webui:** add Needs attention to the admin overview (phase 3) ([#400](https://www.github.com/asbjorjo/VeloTimer/issues/400)) ([ca4b9ef](https://www.github.com/asbjorjo/VeloTimer/commit/ca4b9efb5c7b29374c1b63cb432d20d23e19cac5))

<a name="2.6.0-alpha.7"></a>
## [2.6.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.7) (2026-12-10)

### Features

* **webui:** add activity chart and busy heatmap to the admin overview (phase 2) ([#398](https://www.github.com/asbjorjo/VeloTimer/issues/398)) ([0db9466](https://www.github.com/asbjorjo/VeloTimer/commit/0db94668cd8fbacd055bc85bb34fab7acc0a1d3e))

<a name="2.6.0-alpha.6"></a>
## [2.6.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.6) (2026-12-10)

### Features

* **webui:** add facility admin overview (phase 1) ([#396](https://www.github.com/asbjorjo/VeloTimer/issues/396)) ([4b64537](https://www.github.com/asbjorjo/VeloTimer/commit/4b64537a1d85e82434076787aaa42db0598fcb8f))
* **webui:** add My riding overview at /me ([#397](https://www.github.com/asbjorjo/VeloTimer/issues/397)) ([ccba371](https://www.github.com/asbjorjo/VeloTimer/commit/ccba371876be9b94d17888ce280be47ee7ed212e))

<a name="2.6.0-alpha.5"></a>
## [2.6.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.5) (2026-12-09)

### Bug Fixes

* **statistics:** log background recompute progress at Information ([a0bac63](https://www.github.com/asbjorjo/VeloTimer/commit/a0bac63f24dfe9dc01de0fb8f262a932e289c7b6))
* **statistics:** log background recompute progress at Information ([#391](https://www.github.com/asbjorjo/VeloTimer/issues/391)) ([7c59496](https://www.github.com/asbjorjo/VeloTimer/commit/7c5949637f8addd2d5b719a1f64ac40f4d0efa07))

<a name="2.6.0-alpha.4"></a>
## [2.6.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.4) (2026-12-09)

### Bug Fixes

* **statistics:** log background recompute progress at Information ([#392](https://www.github.com/asbjorjo/VeloTimer/issues/392)) ([3d07317](https://www.github.com/asbjorjo/VeloTimer/commit/3d073178fa42c669c179fbbd7d6d8d026e45f8f1))

<a name="2.6.0-alpha.3"></a>
## [2.6.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.3) (2026-12-09)

### Bug Fixes

* **ci:** add a workflow that rewrites existing release notes ([eee5b3f](https://www.github.com/asbjorjo/VeloTimer/commit/eee5b3fc71c1cc025539dd4554b60560b1bd8a06))
* **ci:** write release notes from the release CHANGELOG sections ([#388](https://www.github.com/asbjorjo/VeloTimer/issues/388)) ([6fe9cde](https://www.github.com/asbjorjo/VeloTimer/commit/6fe9cde24c325c27606216148739d706c9c2f440))
* **ci:** write release notes from the release's CHANGELOG sections ([c2dca28](https://www.github.com/asbjorjo/VeloTimer/commit/c2dca28c97b75788589e6daf6d97ffe90c6e407b))
* **statistics:** skip recompute claims whose owner another worker holds ([46c0896](https://www.github.com/asbjorjo/VeloTimer/commit/46c0896ed62aaedc2cf90c55f757f4602e928b12))
* **statistics:** skip recompute claims whose owner another worker holds ([#389](https://www.github.com/asbjorjo/VeloTimer/issues/389)) ([61554c3](https://www.github.com/asbjorjo/VeloTimer/commit/61554c3e51aa49af35e1ed007139d094a4348216))
* **statistics:** skip recompute claims whose owner another worker holds ([#390](https://www.github.com/asbjorjo/VeloTimer/issues/390)) ([56e2d4b](https://www.github.com/asbjorjo/VeloTimer/commit/56e2d4b066d6c8675f5fb6290ebdeb19b722524a))

<a name="2.6.0-alpha.2"></a>
## [2.6.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.2) (2026-12-09)

### Bug Fixes

* **ci:** release a merge that lands while the previous release runs ([87dc9de](https://www.github.com/asbjorjo/VeloTimer/commit/87dc9defa83800df8d41f795a1baf8cdf51d34bc))
* **ci:** release a merge that lands while the previous release runs ([#386](https://www.github.com/asbjorjo/VeloTimer/issues/386)) ([f5af967](https://www.github.com/asbjorjo/VeloTimer/commit/f5af967bb7a47487767afe63a561461e06f758b2))
* **ci:** release a merge that lands while the previous release runs ([#387](https://www.github.com/asbjorjo/VeloTimer/issues/387)) ([cd5dfbc](https://www.github.com/asbjorjo/VeloTimer/commit/cd5dfbc91c1d6254c4919b92166f560ff9080af7))
* **statistics:** skip transponders another recompute worker holds ([#383](https://www.github.com/asbjorjo/VeloTimer/issues/383)) ([ee5c80b](https://www.github.com/asbjorjo/VeloTimer/commit/ee5c80b0e61ecd47b814be6716f0c811b7c9e39f))

<a name="2.6.0-alpha.1"></a>
## [2.6.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.1) (2026-12-09)

### Features

* **charts:** set log levels for every VeloTime container from global values ([#384](https://www.github.com/asbjorjo/VeloTimer/issues/384)) ([4c1db2c](https://www.github.com/asbjorjo/VeloTimer/commit/4c1db2c5f10f50a1e10024be3e22743c09e6fb05))

### Bug Fixes

* **charts:** set log levels for every VeloTime container from global values ([692be43](https://www.github.com/asbjorjo/VeloTimer/commit/692be43422320ef8502620252b51c9db5eb81c3f))
* **charts:** set log levels for every VeloTime container from global values ([#385](https://www.github.com/asbjorjo/VeloTimer/issues/385)) ([8c6ea2d](https://www.github.com/asbjorjo/VeloTimer/commit/8c6ea2dc1691761ca03f6d62219fd1d6c1cd9268))
* **platform:** name every log category under the VeloTime prefix ([3fd8d4a](https://www.github.com/asbjorjo/VeloTimer/commit/3fd8d4aa2089fec5e7d9121e3a0a6cd4b1060c5e))
* **statistics:** keep background recomputes off the live processor ([#378](https://www.github.com/asbjorjo/VeloTimer/issues/378)) ([fa57d58](https://www.github.com/asbjorjo/VeloTimer/commit/fa57d58332d0f4b00ca4e314a1899618b33ffc04))
* **statistics:** keep background recomputes off the live processor ([#379](https://www.github.com/asbjorjo/VeloTimer/issues/379)) ([e2aa449](https://www.github.com/asbjorjo/VeloTimer/commit/e2aa449c0b19937e26166d9fe389999119a4cf62))
* **statistics:** recompute long ranges in chunks to bound memory ([d686db6](https://www.github.com/asbjorjo/VeloTimer/commit/d686db69951485256596723097d9d1bed0253217))
* **statistics:** recompute long ranges in chunks to bound memory ([#380](https://www.github.com/asbjorjo/VeloTimer/issues/380)) ([147c513](https://www.github.com/asbjorjo/VeloTimer/commit/147c5137509d2bf4e7c43ad3225d68473b2bffac))
* **statistics:** recompute long ranges in chunks to bound memory ([#381](https://www.github.com/asbjorjo/VeloTimer/issues/381)) ([9cffa0b](https://www.github.com/asbjorjo/VeloTimer/commit/9cffa0bca468f004e68cf1c0a831dea08833d451))
* **statistics:** skip transponders another recompute worker holds ([6f13430](https://www.github.com/asbjorjo/VeloTimer/commit/6f13430d483f998b85b085ed7ab22ba7df696859))
* **statistics:** skip transponders another recompute worker holds ([#382](https://www.github.com/asbjorjo/VeloTimer/issues/382)) ([12ecf49](https://www.github.com/asbjorjo/VeloTimer/commit/12ecf49d4f50c05df0d0c9c80fda2de1d7b24791))

<a name="2.6.0-alpha.0"></a>
## [2.6.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.6.0-alpha.0) (2026-12-09)

### Features

* **statistics:** keep background recomputes off the live processor ([#378](https://www.github.com/asbjorjo/VeloTimer/issues/378)) ([f2632da](https://www.github.com/asbjorjo/VeloTimer/commit/f2632daf68fd8bf65ca1ae6a743738d8b99322eb))

<a name="2.5.8"></a>
## [2.5.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.8) (2026-12-09)

### Bug Fixes

* **statistics:** log background recompute progress at Information ([a0bac63](https://www.github.com/asbjorjo/VeloTimer/commit/a0bac63f24dfe9dc01de0fb8f262a932e289c7b6))
* **statistics:** log background recompute progress at Information ([#391](https://www.github.com/asbjorjo/VeloTimer/issues/391)) ([7c59496](https://www.github.com/asbjorjo/VeloTimer/commit/7c5949637f8addd2d5b719a1f64ac40f4d0efa07))

<a name="2.5.7"></a>
## [2.5.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.7) (2026-12-09)

### Bug Fixes

* **statistics:** skip recompute claims whose owner another worker holds ([46c0896](https://www.github.com/asbjorjo/VeloTimer/commit/46c0896ed62aaedc2cf90c55f757f4602e928b12))
* **statistics:** skip recompute claims whose owner another worker holds ([#389](https://www.github.com/asbjorjo/VeloTimer/issues/389)) ([61554c3](https://www.github.com/asbjorjo/VeloTimer/commit/61554c3e51aa49af35e1ed007139d094a4348216))

<a name="2.5.6"></a>
## [2.5.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.6) (2026-12-09)

### Bug Fixes

* **ci:** add a workflow that rewrites existing release notes ([eee5b3f](https://www.github.com/asbjorjo/VeloTimer/commit/eee5b3fc71c1cc025539dd4554b60560b1bd8a06))
* **ci:** write release notes from the release CHANGELOG sections ([#388](https://www.github.com/asbjorjo/VeloTimer/issues/388)) ([6fe9cde](https://www.github.com/asbjorjo/VeloTimer/commit/6fe9cde24c325c27606216148739d706c9c2f440))
* **ci:** write release notes from the release's CHANGELOG sections ([c2dca28](https://www.github.com/asbjorjo/VeloTimer/commit/c2dca28c97b75788589e6daf6d97ffe90c6e407b))

<a name="2.5.5"></a>
## [2.5.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.5) (2026-12-09)

### Bug Fixes

* **ci:** release a merge that lands while the previous release runs ([87dc9de](https://www.github.com/asbjorjo/VeloTimer/commit/87dc9defa83800df8d41f795a1baf8cdf51d34bc))
* **ci:** release a merge that lands while the previous release runs ([#386](https://www.github.com/asbjorjo/VeloTimer/issues/386)) ([f5af967](https://www.github.com/asbjorjo/VeloTimer/commit/f5af967bb7a47487767afe63a561461e06f758b2))

<a name="2.5.4"></a>
## [2.5.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.4) (2026-12-09)

### Bug Fixes

* **charts:** set log levels for every VeloTime container from global values ([692be43](https://www.github.com/asbjorjo/VeloTimer/commit/692be43422320ef8502620252b51c9db5eb81c3f))
* **charts:** set log levels for every VeloTime container from global values ([#385](https://www.github.com/asbjorjo/VeloTimer/issues/385)) ([8c6ea2d](https://www.github.com/asbjorjo/VeloTimer/commit/8c6ea2dc1691761ca03f6d62219fd1d6c1cd9268))
* **platform:** name every log category under the VeloTime prefix ([3fd8d4a](https://www.github.com/asbjorjo/VeloTimer/commit/3fd8d4aa2089fec5e7d9121e3a0a6cd4b1060c5e))

<a name="2.5.3"></a>
## [2.5.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.3) (2026-12-09)

### Bug Fixes

* **statistics:** skip transponders another recompute worker holds ([6f13430](https://www.github.com/asbjorjo/VeloTimer/commit/6f13430d483f998b85b085ed7ab22ba7df696859))
* **statistics:** skip transponders another recompute worker holds ([#382](https://www.github.com/asbjorjo/VeloTimer/issues/382)) ([12ecf49](https://www.github.com/asbjorjo/VeloTimer/commit/12ecf49d4f50c05df0d0c9c80fda2de1d7b24791))

<a name="2.5.2"></a>
## [2.5.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.2) (2026-12-09)

### Bug Fixes

* **statistics:** recompute long ranges in chunks to bound memory ([d686db6](https://www.github.com/asbjorjo/VeloTimer/commit/d686db69951485256596723097d9d1bed0253217))
* **statistics:** recompute long ranges in chunks to bound memory ([#381](https://www.github.com/asbjorjo/VeloTimer/issues/381)) ([9cffa0b](https://www.github.com/asbjorjo/VeloTimer/commit/9cffa0bca468f004e68cf1c0a831dea08833d451))

<a name="2.5.1"></a>
## [2.5.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.1) (2026-12-09)

### Bug Fixes

* **statistics:** keep background recomputes off the live processor ([#378](https://www.github.com/asbjorjo/VeloTimer/issues/378)) ([fa57d58](https://www.github.com/asbjorjo/VeloTimer/commit/fa57d58332d0f4b00ca4e314a1899618b33ffc04))
* **statistics:** keep background recomputes off the live processor ([#379](https://www.github.com/asbjorjo/VeloTimer/issues/379)) ([e2aa449](https://www.github.com/asbjorjo/VeloTimer/commit/e2aa449c0b19937e26166d9fe389999119a4cf62))

<a name="2.5.0"></a>
## [2.5.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.0) (2026-12-09)

### Features

* **platform:** release VeloTimer 2.5.0 ([#377](https://www.github.com/asbjorjo/VeloTimer/issues/377)) ([a04f2e1](https://www.github.com/asbjorjo/VeloTimer/commit/a04f2e14c0a5ff7a84de450579a5deb1137c3677))

<a name="2.5.0-alpha.5"></a>
## [2.5.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.0-alpha.5) (2026-12-09)

### Bug Fixes

* **charts:** run the WebUI as Production by default ([#376](https://www.github.com/asbjorjo/VeloTimer/issues/376)) ([3a5ec88](https://www.github.com/asbjorjo/VeloTimer/commit/3a5ec88454cf2c8e24fb97fb902bf3c954a6ce23))
* **displays:** keep public screens up when the Access lookup times out ([#375](https://www.github.com/asbjorjo/VeloTimer/issues/375)) ([a4550c6](https://www.github.com/asbjorjo/VeloTimer/commit/a4550c67f9c395c0d6fe5f900ee56f4227dc5f38))

<a name="2.5.0-alpha.4"></a>
## [2.5.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.0-alpha.4) (2026-12-08)

### Features

* **webui:** resolve statistics configuration names in the BFF ([#374](https://www.github.com/asbjorjo/VeloTimer/issues/374)) ([f3e6a6d](https://www.github.com/asbjorjo/VeloTimer/commit/f3e6a6d0977f88153a53a142fba4badc7b986bf4))

<a name="2.5.0-alpha.3"></a>
## [2.5.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.0-alpha.3) (2026-12-08)

### Bug Fixes

* **webui:** show names in admin id selects ([#373](https://www.github.com/asbjorjo/VeloTimer/issues/373)) ([479f688](https://www.github.com/asbjorjo/VeloTimer/commit/479f68861c848e171bdedf1affebe47e712f3f1f))

<a name="2.5.0-alpha.2"></a>
## [2.5.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.0-alpha.2) (2026-12-08)

### Bug Fixes

* **webui:** show names in statistics configuration editor selects ([#372](https://www.github.com/asbjorjo/VeloTimer/issues/372)) ([5aedd7f](https://www.github.com/asbjorjo/VeloTimer/commit/5aedd7f4057bfe4a8a2c007120e082bd062b33e7))

<a name="2.5.0-alpha.1"></a>
## [2.5.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.0-alpha.1) (2026-12-08)

### Features

* **statistics:** rank the Hall of Fame by gender and age group ([#370](https://www.github.com/asbjorjo/VeloTimer/issues/370)) ([0d8bd64](https://www.github.com/asbjorjo/VeloTimer/commit/0d8bd64463a6e0314e5ecd7332fc644da95fc86a))

<a name="2.5.0-alpha.0"></a>
## [2.5.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.5.0-alpha.0) (2026-12-08)

### Features

* **statistics:** let required intermediate points match all or any ([#369](https://www.github.com/asbjorjo/VeloTimer/issues/369)) ([80e2436](https://www.github.com/asbjorjo/VeloTimer/commit/80e2436accca91ed661997a80b896a315641b380))

<a name="2.4.0"></a>
## [2.4.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0) (2026-12-08)

### Features

* **platform:** release VeloTimer 2.4.0 ([#368](https://www.github.com/asbjorjo/VeloTimer/issues/368)) ([10a5d72](https://www.github.com/asbjorjo/VeloTimer/commit/10a5d727e87a088366c7c798dce1602e0efff039))

<a name="2.4.0-alpha.12"></a>
## [2.4.0-alpha.12](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.12) (2026-12-07)

### Features

* **statistics:** keep the best Multi window per set instead of per session ([#367](https://www.github.com/asbjorjo/VeloTimer/issues/367)) ([eba5bba](https://www.github.com/asbjorjo/VeloTimer/commit/eba5bba8db27a00e87400b57d652e106aff33f38))

<a name="2.4.0-alpha.11"></a>
## [2.4.0-alpha.11](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.11) (2026-12-07)

### Features

* **agent:** show replay reject reasons in admin replay history ([#364](https://www.github.com/asbjorjo/VeloTimer/issues/364)) ([f97087a](https://www.github.com/asbjorjo/VeloTimer/commit/f97087a21c3ecab4eca5b9d7e3d20773a942cad8))
* **statistics:** time skating distances as distance windows on a dev ice oval ([#366](https://www.github.com/asbjorjo/VeloTimer/issues/366)) ([9150cbc](https://www.github.com/asbjorjo/VeloTimer/commit/9150cbcf8a271078b01bba8100d2161fe00a848e))

<a name="2.4.0-alpha.10"></a>
## [2.4.0-alpha.10](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.10) (2026-12-07)

### Features

* **webui:** open on the host's sport with a sport switcher and ice palette ([#365](https://www.github.com/asbjorjo/VeloTimer/issues/365)) ([74ec251](https://www.github.com/asbjorjo/VeloTimer/commit/74ec251074f044ca36d12678af15554f58ef2412))

<a name="2.4.0-alpha.9"></a>
## [2.4.0-alpha.9](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.9) (2026-12-07)

### Features

* **webui:** follow the sport in exports, info screens, Today and live callouts ([#363](https://www.github.com/asbjorjo/VeloTimer/issues/363)) ([4870149](https://www.github.com/asbjorjo/VeloTimer/commit/4870149e0f99fbb1cf338c6d964629dedc2bc5d5))

<a name="2.4.0-alpha.8"></a>
## [2.4.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.8) (2026-12-07)

### Features

* **webui:** edit facility sports and list Hall of Fame tabs per sport ([#362](https://www.github.com/asbjorjo/VeloTimer/issues/362)) ([daf13a5](https://www.github.com/asbjorjo/VeloTimer/commit/daf13a52c7a603f9078cc4d47d5aa3208fe4fdf8))

<a name="2.4.0-alpha.7"></a>
## [2.4.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.7) (2026-12-07)

### Features

* **statistics:** filter statistics items by sport and list Hall of Fame categories per sport ([#359](https://www.github.com/asbjorjo/VeloTimer/issues/359)) ([071e510](https://www.github.com/asbjorjo/VeloTimer/commit/071e510a37380ed86790197c64a205a89e1bcaa9))

<a name="2.4.0-alpha.6"></a>
## [2.4.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.6) (2026-12-07)

### Features

* **statistics:** build sessions per facility sport and consume sport changes ([#357](https://www.github.com/asbjorjo/VeloTimer/issues/357)) ([2d3db5d](https://www.github.com/asbjorjo/VeloTimer/commit/2d3db5d69659ab0b84b62e9c1ffe637cd5098189))

### Bug Fixes

* **webui:** link fingerprinted assets so CSS caches as immutable ([#360](https://www.github.com/asbjorjo/VeloTimer/issues/360)) ([934a03a](https://www.github.com/asbjorjo/VeloTimer/commit/934a03ac365455350823206c101bf58a72267a6b))

<a name="2.4.0-alpha.5"></a>
## [2.4.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.5) (2026-12-07)

### Bug Fixes

* **ci:** restore develop's prerelease versions after the 2.3.2 back-merge ([#361](https://www.github.com/asbjorjo/VeloTimer/issues/361)) ([8293f2e](https://www.github.com/asbjorjo/VeloTimer/commit/8293f2ec1fffe6c5c667a78dab26b6918380045a))
* **displays:** show the last good content on basic screens when Displays times out ([aeca614](https://www.github.com/asbjorjo/VeloTimer/commit/aeca6145d36a79fa4c5ab953ba455f217296a86e))
* **displays:** show the last good content on basic screens when Displays times out ([#356](https://www.github.com/asbjorjo/VeloTimer/issues/356)) ([34c7b59](https://www.github.com/asbjorjo/VeloTimer/commit/34c7b59fa3cc32a7015d808550f60f6a6e932206))
* **displays:** show the last good content on basic screens when Displays times out ([#358](https://www.github.com/asbjorjo/VeloTimer/issues/358)) ([3e7181a](https://www.github.com/asbjorjo/VeloTimer/commit/3e7181aead47716862b5f091a9b9d57136561a8e))
* **facilities:** fall back to the known visibility snapshot after 2 s ([2693ea7](https://www.github.com/asbjorjo/VeloTimer/commit/2693ea763cd6346aa44ade6e8995eb75a80bae22))

<a name="2.4.0-alpha.4"></a>
## [2.4.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.4) (2026-12-07)

### Features

* **facilities:** add dated sport assignments per facility ([#352](https://www.github.com/asbjorjo/VeloTimer/issues/352)) ([b680b01](https://www.github.com/asbjorjo/VeloTimer/commit/b680b01af11dd4b8dd9274720cfc9493c69579d2))

<a name="2.4.0-alpha.3"></a>
## [2.4.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.3) (2026-12-07)

### Bug Fixes

* **ci:** keep develop's prerelease versions when a hotfix merges back ([#355](https://www.github.com/asbjorjo/VeloTimer/issues/355)) ([e93a156](https://www.github.com/asbjorjo/VeloTimer/commit/e93a156d0cc7e5aac7cf533fa563b65d0d08c819))

<a name="2.4.0-alpha.2"></a>
## [2.4.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.2) (2026-12-07)

### Bug Fixes

* **ci:** restore develop's prerelease versions after the 2.3.1 back-merge ([#354](https://www.github.com/asbjorjo/VeloTimer/issues/354)) ([5759ffe](https://www.github.com/asbjorjo/VeloTimer/commit/5759ffe42667e26bd8048a8920f5ab101892a89a))
* **statistics:** probe the Hall of Fame lap speed index without joins ([#351](https://www.github.com/asbjorjo/VeloTimer/issues/351)) ([f2f61f1](https://www.github.com/asbjorjo/VeloTimer/commit/f2f61f1ee2a2d1a0411920f6f937f72bba1e481c))
* **statistics:** probe the Hall of Fame lap speed index without joins ([#353](https://www.github.com/asbjorjo/VeloTimer/issues/353)) ([d133f6d](https://www.github.com/asbjorjo/VeloTimer/commit/d133f6ddd132c140eda22ac60dd819c9e6207955))

<a name="2.4.0-alpha.1"></a>
## [2.4.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.1) (2026-12-07)

### Bug Fixes

* **statistics:** probe the Hall of Fame lap speed index without joins ([#351](https://www.github.com/asbjorjo/VeloTimer/issues/351)) ([28253bd](https://www.github.com/asbjorjo/VeloTimer/commit/28253bdf71a160d36857a6a9f6027f1a900163eb))

<a name="2.4.0-alpha.0"></a>
## [2.4.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.4.0-alpha.0) (2026-12-07)

### Features

* **statistics:** take the lap from the facility layout and Hall of Fame categories from items ([#350](https://www.github.com/asbjorjo/VeloTimer/issues/350)) ([8c56067](https://www.github.com/asbjorjo/VeloTimer/commit/8c560675ddb2f0dba3f0bda598ea490932ba4993))

<a name="2.3.2"></a>
## [2.3.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.3.2) (2026-12-07)

### Bug Fixes

* **displays:** show the last good content on basic screens when Displays times out ([aeca614](https://www.github.com/asbjorjo/VeloTimer/commit/aeca6145d36a79fa4c5ab953ba455f217296a86e))
* **displays:** show the last good content on basic screens when Displays times out ([#358](https://www.github.com/asbjorjo/VeloTimer/issues/358)) ([3e7181a](https://www.github.com/asbjorjo/VeloTimer/commit/3e7181aead47716862b5f091a9b9d57136561a8e))
* **facilities:** fall back to the known visibility snapshot after 2 s ([2693ea7](https://www.github.com/asbjorjo/VeloTimer/commit/2693ea763cd6346aa44ade6e8995eb75a80bae22))

<a name="2.3.1"></a>
## [2.3.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.3.1) (2026-12-07)

### Bug Fixes

* **statistics:** probe the Hall of Fame lap speed index without joins ([#351](https://www.github.com/asbjorjo/VeloTimer/issues/351)) ([f2f61f1](https://www.github.com/asbjorjo/VeloTimer/commit/f2f61f1ee2a2d1a0411920f6f937f72bba1e481c))
* **statistics:** probe the Hall of Fame lap speed index without joins ([#353](https://www.github.com/asbjorjo/VeloTimer/issues/353)) ([d133f6d](https://www.github.com/asbjorjo/VeloTimer/commit/d133f6ddd132c140eda22ac60dd819c9e6207955))

<a name="2.3.1-alpha.0"></a>
## [2.3.1-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.3.1-alpha.0) (2026-12-06)

### Bug Fixes

* **ci:** treat a no-bump prerelease after a stable release as nothing to release ([#348](https://www.github.com/asbjorjo/VeloTimer/issues/348)) ([8a2ff5d](https://www.github.com/asbjorjo/VeloTimer/commit/8a2ff5dcbe2882c82e0a460bce2d168c2925d1a3))

<a name="2.3.0"></a>
## [2.3.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.3.0) (2026-12-06)

### Features

* **messaging:** size agent and timing topics to 5 GB ([#346](https://www.github.com/asbjorjo/VeloTimer/issues/346)) ([f507722](https://www.github.com/asbjorjo/VeloTimer/commit/f50772255b93fbd16aa1d6e31b4fd85390219554))
* **platform:** release VeloTimer 2.3.0 ([#345](https://www.github.com/asbjorjo/VeloTimer/issues/345)) ([644f1b9](https://www.github.com/asbjorjo/VeloTimer/commit/644f1b94661f8f03c98ad19f05b4d8734185d8d9))

### Bug Fixes

* **webui:** refresh notices on tab focus right after start ([#347](https://www.github.com/asbjorjo/VeloTimer/issues/347)) ([a5ef234](https://www.github.com/asbjorjo/VeloTimer/commit/a5ef234ad5f2ff2bfcc358512dabff439abc21fd))

<a name="2.3.0-alpha.1"></a>
## [2.3.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.3.0-alpha.1) (2026-12-05)

### Features

* **charts:** restart deployments when their secrets change ([#343](https://www.github.com/asbjorjo/VeloTimer/issues/343)) ([e0c733a](https://www.github.com/asbjorjo/VeloTimer/commit/e0c733a6ea2e3fa10ca18c391eb2c0690dcfb1c6))

<a name="2.3.0-alpha.0"></a>
## [2.3.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.3.0-alpha.0) (2026-12-05)

### Features

* Add authentication to modules ([89b9df6](https://www.github.com/asbjorjo/VeloTimer/commit/89b9df66b7d9f1bb5ab2a012e03a728ebea1cc7d))
* Add basic functionality to modules for timing, statistics and facility setup ([ff5ec1f](https://www.github.com/asbjorjo/VeloTimer/commit/ff5ec1f5c9471c39e5b468cf3ebb04572ad493ab))
* Add client for keycloak account API ([9525e8f](https://www.github.com/asbjorjo/VeloTimer/commit/9525e8ff1b4214b67a6949537af290d297371b48))
* Add docker support to api host ([9117bd2](https://www.github.com/asbjorjo/VeloTimer/commit/9117bd247c9ab88883712320031edc84b89c913d))
* add time-bound timing associations and event-time resolution ([#117](https://www.github.com/asbjorjo/VeloTimer/issues/117)) ([77a0425](https://www.github.com/asbjorjo/VeloTimer/commit/77a042506fe7f40efef4c1f8bb37f5fd86e2fc7f))
* Allow unlinking providers ([ae38565](https://www.github.com/asbjorjo/VeloTimer/commit/ae38565f05a36240904b3e42b7aa557daff130da))
* Auto-generate all clients on build ([c889c91](https://www.github.com/asbjorjo/VeloTimer/commit/c889c91501b3687031ac7a9497f3aa9f02de11e6))
* Auto-generate API client ([abcd444](https://www.github.com/asbjorjo/VeloTimer/commit/abcd44443f08e573241b614e2ec1371a0c2c76e8))
* Extend token expiration duration to 7 days ([22b47e4](https://www.github.com/asbjorjo/VeloTimer/commit/22b47e4c8617e0a344caac1e25a58c8abf558257))
* frontend localization and Profiles preferences ([#110](https://www.github.com/asbjorjo/VeloTimer/issues/110)) ([a5a80f1](https://www.github.com/asbjorjo/VeloTimer/commit/a5a80f14b04af4077b8bce7444b4254ff6e217bb))
* Generate OpenAPI specs at build ([d9cf32f](https://www.github.com/asbjorjo/VeloTimer/commit/d9cf32ff293a0d444385f190384e7774361770d1))
* Pass kc_action for application initiated actions ([6374fc2](https://www.github.com/asbjorjo/VeloTimer/commit/6374fc275448f2ddff5e5f4d14c5314a8761a56e))
* Try to add link for social providers on account ([8adda6a](https://www.github.com/asbjorjo/VeloTimer/commit/8adda6a79da004b5c3f239fecde049d411f8f80a))
* User Duende library for token handling ([c1f070e](https://www.github.com/asbjorjo/VeloTimer/commit/c1f070e5e42ed2e221eca49698980ed77450ce34))
* **access:** let managers grant directly to existing users ([#260](https://www.github.com/asbjorjo/VeloTimer/issues/260)) ([e61813b](https://www.github.com/asbjorjo/VeloTimer/commit/e61813bcd91449e3331bc44cae9ee01035e57709))
* **access:** let platform admins coach any rider without an invite ([#306](https://www.github.com/asbjorjo/VeloTimer/issues/306)) ([56feda9](https://www.github.com/asbjorjo/VeloTimer/commit/56feda986c9bd0c30d49a291be67971dd2002a7f))
* **access:** personal access tokens for live lap times (live feed phase 5) ([#284](https://www.github.com/asbjorjo/VeloTimer/issues/284)) ([e777f0c](https://www.github.com/asbjorjo/VeloTimer/commit/e777f0c4b0ef81e415ccadd7e17263506061b1a4))
* **access:** replace Keycloak roles with Access grants (access phases 1-4) ([#218](https://www.github.com/asbjorjo/VeloTimer/issues/218)) ([0256203](https://www.github.com/asbjorjo/VeloTimer/commit/02562032dd7d0faada0a1c6e4783c3773b2d3718))
* **agent:** add a Docker Compose deployment for the legacy agent ([#205](https://www.github.com/asbjorjo/VeloTimer/issues/205)) ([47eeb29](https://www.github.com/asbjorjo/VeloTimer/commit/47eeb29fdc099010159a8eb7c3898e0f48d5467e))
* **agent:** add deterministic UUIDv5 passing ID helper and hardware passing ID ([#143](https://www.github.com/asbjorjo/VeloTimer/issues/143)) ([3c41196](https://www.github.com/asbjorjo/VeloTimer/commit/3c411963952c6746515948ebddde20940d1ec45a))
* **agent:** add optional loop status and passing signal fields ([#156](https://www.github.com/asbjorjo/VeloTimer/issues/156)) ([09e4aaf](https://www.github.com/asbjorjo/VeloTimer/commit/09e4aafb1d276c5f82d00a360fede298cd0752e0))
* **agent:** add VeloTimer v1 legacy replay agent ([#173](https://www.github.com/asbjorjo/VeloTimer/issues/173)) ([e9fcf64](https://www.github.com/asbjorjo/VeloTimer/commit/e9fcf64508eb4461f462fe0c7b787c251a01f14f))
* **agent:** enroll agents and connect with refreshed Service Bus tokens ([#312](https://www.github.com/asbjorjo/VeloTimer/issues/312)) ([40023d2](https://www.github.com/asbjorjo/VeloTimer/commit/40023d2057a7beea20d841b242a93c24f1a1fd86))
* **agent:** passing replay phase 1, agent capability reports and control topic ([#157](https://www.github.com/asbjorjo/VeloTimer/issues/157)) ([8705dd2](https://www.github.com/asbjorjo/VeloTimer/commit/8705dd2a32b2354cdb57500a16778239bd9ca86b))
* **agent:** passing replay phase 2, AgentStore replays end to end ([#163](https://www.github.com/asbjorjo/VeloTimer/issues/163)) ([a8629ca](https://www.github.com/asbjorjo/VeloTimer/commit/a8629ca5ecb62e0708c6954f3ce68e5dd01935dc))
* **agent:** passing replay phase 3, replays from the timing source ([#169](https://www.github.com/asbjorjo/VeloTimer/issues/169)) ([1a021ba](https://www.github.com/asbjorjo/VeloTimer/commit/1a021ba99cceea3454d921133a0deb886d17c68c))
* **agent:** reject passing replays while the agent is paused ([#170](https://www.github.com/asbjorjo/VeloTimer/issues/170)) ([3d5cb28](https://www.github.com/asbjorjo/VeloTimer/commit/3d5cb28e5ec488d98191e0464bc60502fdc37ba3))
* **agent:** report source loss, timeouts and rejected records in source replays ([#171](https://www.github.com/asbjorjo/VeloTimer/issues/171)) ([64a14ae](https://www.github.com/asbjorjo/VeloTimer/commit/64a14ae591d11a9f509370326e84ff39cc032193))
* **agents:** add add-ef-migration skill ([1882089](https://www.github.com/asbjorjo/VeloTimer/commit/188208930f2860f7070cf5e7d678160ffcc35e35))
* **agents:** add add-message-event skill ([3df5740](https://www.github.com/asbjorjo/VeloTimer/commit/3df5740c6acb0412902b13fb5ab5fdaed21aafb4))
* **agents:** add Planner agent for research notes and plans ([40fa9d8](https://www.github.com/asbjorjo/VeloTimer/commit/40fa9d8e900c901041a073080cc72df075cd07c1))
* **agents:** add run-and-verify-ui skill ([b10d541](https://www.github.com/asbjorjo/VeloTimer/commit/b10d5419dc722657b220fc7ddd0c580121f141b2))
* **agents:** add run-tests-locally skill with PostgreSQL helper ([8d7f8e1](https://www.github.com/asbjorjo/VeloTimer/commit/8d7f8e19d0e46cb46e8cc2defc5b1429b8cf5be5))
* **agents:** add update-api-contract skill ([552be90](https://www.github.com/asbjorjo/VeloTimer/commit/552be90f5c1c7a8ff6683100bf622b727e0d7ade))
* **agents:** add validate-charts skill ([df3c955](https://www.github.com/asbjorjo/VeloTimer/commit/df3c955ee9603851a857f98fa28080d7e04d7ce4))
* **agents:** load repository instructions and specialists in Claude Code ([6c2dac2](https://www.github.com/asbjorjo/VeloTimer/commit/6c2dac2fcd3416b2971fc9f339cc36c423eb3c24))
* **cache:** add phase-three versioned module caching ([#113](https://www.github.com/asbjorjo/VeloTimer/issues/113)) ([829b5cd](https://www.github.com/asbjorjo/VeloTimer/commit/829b5cd2abd52619789723713734680691b31c71))
* **charts:** let clusters set processor session slots ([#301](https://www.github.com/asbjorjo/VeloTimer/issues/301)) ([584f2d0](https://www.github.com/asbjorjo/VeloTimer/commit/584f2d0d69750feae6d64f6995aca974c3340394))
* **charts:** roll out services without losing their API backend ([#303](https://www.github.com/asbjorjo/VeloTimer/issues/303)) ([f04da41](https://www.github.com/asbjorjo/VeloTimer/commit/f04da4168c6b59aba6739ee048f95169a0e3683f))
* **charts:** run schema migrations as release hooks ([b7c027c](https://www.github.com/asbjorjo/VeloTimer/commit/b7c027c801dfe1fb3d6c6a5a3523651571343d56))
* **charts:** scale replay processors to zero with KEDA ([#307](https://www.github.com/asbjorjo/VeloTimer/issues/307)) ([fd7221b](https://www.github.com/asbjorjo/VeloTimer/commit/fd7221be19e81912d6573956ca891a325c9adbb7))
* **ci:** release stable versions from master ([#320](https://www.github.com/asbjorjo/VeloTimer/issues/320)) ([dc96c1a](https://www.github.com/asbjorjo/VeloTimer/commit/dc96c1a8ecab7810d947b3e9d2adf67834bca789))
* **displays:** add a result threshold to info screen result panels ([#315](https://www.github.com/asbjorjo/VeloTimer/issues/315)) ([01187b2](https://www.github.com/asbjorjo/VeloTimer/commit/01187b24a98fa3f493558694576eecdea2c5b511))
* **displays:** add start and end times to custom display periods ([#239](https://www.github.com/asbjorjo/VeloTimer/issues/239)) ([07980d4](https://www.github.com/asbjorjo/VeloTimer/commit/07980d44832659f817e98b4054e531570cfc7545))
* **displays:** add the Displays service and Statistics info-screen reads ([#210](https://www.github.com/asbjorjo/VeloTimer/issues/210)) ([06faef6](https://www.github.com/asbjorjo/VeloTimer/commit/06faef603f4c880563fab87711e008228609b290))
* **displays:** info screens with live statistics, admin editor and dev seeds ([#214](https://www.github.com/asbjorjo/VeloTimer/issues/214)) ([00eb11b](https://www.github.com/asbjorjo/VeloTimer/commit/00eb11b0a44abf116c5d0c81aa7abb34168e6049))
* **displays:** let info screen panels hide their title bar ([#318](https://www.github.com/asbjorjo/VeloTimer/issues/318)) ([c33a0b0](https://www.github.com/asbjorjo/VeloTimer/commit/c33a0b0c4d211e527227a163b9afe5cdf444a474))
* **displays:** light or dark header and footer background on info screens ([#258](https://www.github.com/asbjorjo/VeloTimer/issues/258)) ([b54cb2f](https://www.github.com/asbjorjo/VeloTimer/commit/b54cb2f3dcc88b5694ec3fc76ce3a9eb2a5a3ba8))
* **displays:** show an inactive page while Info screens is off ([#276](https://www.github.com/asbjorjo/VeloTimer/issues/276)) ([7000626](https://www.github.com/asbjorjo/VeloTimer/commit/70006260a3f3aa3adca49300872b31109d63b9ed))
* **displays:** show the updated time on the left of the info screen footer ([#261](https://www.github.com/asbjorjo/VeloTimer/issues/261)) ([67f1ee9](https://www.github.com/asbjorjo/VeloTimer/commit/67f1ee9dfa6fa436c246b761b643e1559fcde439))
* **facilities:** add manual facility subscriptions (phase 1) ([#267](https://www.github.com/asbjorjo/VeloTimer/issues/267)) ([d331f7d](https://www.github.com/asbjorjo/VeloTimer/commit/d331f7d46a96888d39a219ed462a3a4cfd1c8689))
* **facilities:** expose facility list, layouts and course points to apps ([#339](https://www.github.com/asbjorjo/VeloTimer/issues/339)) ([57adde9](https://www.github.com/asbjorjo/VeloTimer/commit/57adde94108f95963dc13d5bbc8060bb8c942a35))
* **facilities:** give each facility its own time zone ([#226](https://www.github.com/asbjorjo/VeloTimer/issues/226)) ([77cf455](https://www.github.com/asbjorjo/VeloTimer/commit/77cf455371c06cb23e5b0f58a1b0ffc28c992701))
* **facilities:** let facility admins switch live timing off ([#340](https://www.github.com/asbjorjo/VeloTimer/issues/340)) ([1e8db1c](https://www.github.com/asbjorjo/VeloTimer/commit/1e8db1c2c14841642918b71ba8658adb62b0796a))
* **facilities:** time-bound course layouts and config change recompute (replay-safe Phase 3) ([#149](https://www.github.com/asbjorjo/VeloTimer/issues/149)) ([f2198e3](https://www.github.com/asbjorjo/VeloTimer/commit/f2198e3d46069a6fdb4ed75a18d23865071f924e))
* **messagebus:** deploy Service Bus topology via Helm pre-install/upgrade hook ([#121](https://www.github.com/asbjorjo/VeloTimer/issues/121)) ([f8538e1](https://www.github.com/asbjorjo/VeloTimer/commit/f8538e1609390c3f1a4880a50113a039c10a9337))
* **notifications:** add bell and banner with cookie hides and prerender ([#190](https://www.github.com/asbjorjo/VeloTimer/issues/190)) ([e587c6e](https://www.github.com/asbjorjo/VeloTimer/commit/e587c6e9f96c68f56dc128cb9f069c166eab1528))
* **notifications:** add realtime snackbars and scoped dismissals ([#124](https://www.github.com/asbjorjo/VeloTimer/issues/124)) ([25bcd57](https://www.github.com/asbjorjo/VeloTimer/commit/25bcd5749236320aa668e0c95db79042fd317e05))
* **notifications:** facility-scoped notices ([#336](https://www.github.com/asbjorjo/VeloTimer/issues/336)) ([12a2c31](https://www.github.com/asbjorjo/VeloTimer/commit/12a2c31e210ca4ed743e05eeeafbe1260b138438))
* **notifications:** hide notices automatically once seen ([#299](https://www.github.com/asbjorjo/VeloTimer/issues/299)) ([3588c3e](https://www.github.com/asbjorjo/VeloTimer/commit/3588c3e5320c58076a78824bf6c1b9e68e0739b8))
* **notifications:** pick notice recipients and roles instead of typing raw values ([#247](https://www.github.com/asbjorjo/VeloTimer/issues/247)) ([4f65596](https://www.github.com/asbjorjo/VeloTimer/commit/4f65596ee29aa5342e81001d0448b811b924117b))
* **passing-migration:** add the plan ([f8c4b77](https://www.github.com/asbjorjo/VeloTimer/commit/f8c4b77925053b2844a97cfafa29dee778c38354))
* **preferences:** add user units and time display settings ([#112](https://www.github.com/asbjorjo/VeloTimer/issues/112)) ([a08ed9e](https://www.github.com/asbjorjo/VeloTimer/commit/a08ed9e8dee1cc1335b4fc04f083131e541184a6))
* **profiles:** let users choose a 12- or 24-hour clock ([#235](https://www.github.com/asbjorjo/VeloTimer/issues/235)) ([34695ec](https://www.github.com/asbjorjo/VeloTimer/commit/34695ece29d5ae1ab5f8bc350589d49deb7b2daf))
* **profiles:** let users choose a numeric date format ([#238](https://www.github.com/asbjorjo/VeloTimer/issues/238)) ([de33e14](https://www.github.com/asbjorjo/VeloTimer/commit/de33e1417016fe2b3818cd4b3ecdddea6493cff4))
* **profiles:** save the theme mode to the signed-in account ([#225](https://www.github.com/asbjorjo/VeloTimer/issues/225)) ([ef6a8af](https://www.github.com/asbjorjo/VeloTimer/commit/ef6a8af23c1c4c1d58ce4c6d5fcc63b7a21a8488))
* **statistics:** add admin controls for invalid statistics entries ([#126](https://www.github.com/asbjorjo/VeloTimer/issues/126)) ([7914aac](https://www.github.com/asbjorjo/VeloTimer/commit/7914aac5ee2175d758d03571dfa17e27619dce09))
* **statistics:** add admin database storage page ([#290](https://www.github.com/asbjorjo/VeloTimer/issues/290)) ([9b21f19](https://www.github.com/asbjorjo/VeloTimer/commit/9b21f195e0462d6b4a0ae77882660e3bf1e14895))
* **statistics:** add basic tabbed hall of fame ([#122](https://www.github.com/asbjorjo/VeloTimer/issues/122)) ([77dfa70](https://www.github.com/asbjorjo/VeloTimer/commit/77dfa700161cf2d908c7a25bcffad14c1478aec0))
* **statistics:** add public filtered statistics views ([#111](https://www.github.com/asbjorjo/VeloTimer/issues/111)) ([60add28](https://www.github.com/asbjorjo/VeloTimer/commit/60add2823e1a7b1246e6ba9ba14d4f142cb4f7b8))
* **statistics:** add rider session owner, moving time and session API ([#176](https://www.github.com/asbjorjo/VeloTimer/issues/176)) ([9612470](https://www.github.com/asbjorjo/VeloTimer/commit/96124709510c5a00567f3126c189c5594c90b860))
* **statistics:** add statistics approval thresholds and historical revalidation ([#118](https://www.github.com/asbjorjo/VeloTimer/issues/118)) ([8b55110](https://www.github.com/asbjorjo/VeloTimer/commit/8b551103f5957a239c4194763f01ec93fc602eeb))
* **statistics:** coach live streams and Squad live page ([#256](https://www.github.com/asbjorjo/VeloTimer/issues/256)) ([cb831b0](https://www.github.com/asbjorjo/VeloTimer/commit/cb831b0edea16e78837c63e54ce38c7f2c6049e1))
* **statistics:** dated installation assignments and config versions (replay-safe Phase 4) ([#150](https://www.github.com/asbjorjo/VeloTimer/issues/150)) ([a4bcafc](https://www.github.com/asbjorjo/VeloTimer/commit/a4bcafc0944e184431c52689dedc94e177741174))
* **statistics:** filter and sort admin entries from table headers ([#127](https://www.github.com/asbjorjo/VeloTimer/issues/127)) ([91e5417](https://www.github.com/asbjorjo/VeloTimer/commit/91e5417d270911db50b3b163bf069c4cce4f473f))
* **statistics:** hide facilities without Website (facility subscriptions phase 2) ([#272](https://www.github.com/asbjorjo/VeloTimer/issues/272)) ([9449032](https://www.github.com/asbjorjo/VeloTimer/commit/9449032becdee7c9b0184e525729da4cd633454e))
* **statistics:** keep only each session's best long Multi window ([#293](https://www.github.com/asbjorjo/VeloTimer/issues/293)) ([815a25c](https://www.github.com/asbjorjo/VeloTimer/commit/815a25cb5e1652d2e9f6e62dff5f6a1fdf735055))
* **statistics:** live rider lap times plan and phase 1 stream ([#252](https://www.github.com/asbjorjo/VeloTimer/issues/252)) ([46bb99c](https://www.github.com/asbjorjo/VeloTimer/commit/46bb99c337169388a834bdabf3e2e219d827cd82))
* **statistics:** mark derny-paced times and leave them out of the Hall of Fame ([#337](https://www.github.com/asbjorjo/VeloTimer/issues/337)) ([06d57f6](https://www.github.com/asbjorjo/VeloTimer/commit/06d57f625a64b5a9610ba7fa8a90d81d92e342ba))
* **statistics:** persist riding sessions in the recompute ([#175](https://www.github.com/asbjorjo/VeloTimer/issues/175)) ([6cc842f](https://www.github.com/asbjorjo/VeloTimer/commit/6cc842f5ca760fbee043a9ecbf8a1ed97db16fcd))
* **statistics:** preload hall of fame categories ([#131](https://www.github.com/asbjorjo/VeloTimer/issues/131)) ([327237b](https://www.github.com/asbjorjo/VeloTimer/commit/327237ba33e12b126213a33d31bd89cfff702ecb))
* **statistics:** raise the riding session gap to one hour ([#295](https://www.github.com/asbjorjo/VeloTimer/issues/295)) ([aadb77c](https://www.github.com/asbjorjo/VeloTimer/commit/aadb77c613c30f42dedba9d68f486a48411ec332))
* **statistics:** recompute operations, backlog metrics and DLQ alerts (replay-safe Phase 5) ([#152](https://www.github.com/asbjorjo/VeloTimer/issues/152)) ([49af510](https://www.github.com/asbjorjo/VeloTimer/commit/49af5108c581818d988336655409656930a4afde))
* **statistics:** recompute samples and entries from passing facts (replay-safe Phase 2) ([#142](https://www.github.com/asbjorjo/VeloTimer/issues/142)) ([32445e9](https://www.github.com/asbjorjo/VeloTimer/commit/32445e9b27998a0bbde781f36663b9135afda8ea))
* **statistics:** reconcile profiles on ownership changes ([5043e48](https://www.github.com/asbjorjo/VeloTimer/commit/5043e48a6ba3c002bafbdd124216fba1dbbed672))
* **statistics:** serve Swagger UI on the dev cluster ([#262](https://www.github.com/asbjorjo/VeloTimer/issues/262)) ([6520582](https://www.github.com/asbjorjo/VeloTimer/commit/6520582a16ff01cea117f86082f90c3bef99166f))
* **statistics:** show entry contributions inline ([#128](https://www.github.com/asbjorjo/VeloTimer/issues/128)) ([cf75969](https://www.github.com/asbjorjo/VeloTimer/commit/cf75969b0ffd786e34a902d838af2bc57e4660d6))
* **statistics:** show results for all configurations of an item ([#316](https://www.github.com/asbjorjo/VeloTimer/issues/316)) ([5453b76](https://www.github.com/asbjorjo/VeloTimer/commit/5453b76583fa1c24f158d948a6dd7f28386d7842))
* **statistics:** show riders their personal bests, lap count and top 10 ([#300](https://www.github.com/asbjorjo/VeloTimer/issues/300)) ([4987c2a](https://www.github.com/asbjorjo/VeloTimer/commit/4987c2a0514a8fa7c75f465fd123baa578ab24a1))
* **statistics:** store integer keys for item, config, version and facility ([#298](https://www.github.com/asbjorjo/VeloTimer/issues/298)) ([56871eb](https://www.github.com/asbjorjo/VeloTimer/commit/56871eb174c4f5c08115eaa119052bdc2cf19d0f))
* **statistics:** support facility-specific lap distances ([#130](https://www.github.com/asbjorjo/VeloTimer/issues/130)) ([a0a56d5](https://www.github.com/asbjorjo/VeloTimer/commit/a0a56d52e7bc7e11cb93f7d43e1ef6b3788f5b27))
* **statistics:** third-party access to live lap times ([#257](https://www.github.com/asbjorjo/VeloTimer/issues/257)) ([1b93100](https://www.github.com/asbjorjo/VeloTimer/commit/1b9310001c2ee0a4fe5cd2e1ce666a646879dc65))
* **statistics:** warn riders when their transponder battery may be low ([#335](https://www.github.com/asbjorjo/VeloTimer/issues/335)) ([b63974c](https://www.github.com/asbjorjo/VeloTimer/commit/b63974c48026e2185f51c244b699968381b1a4b1))
* **timing:** accept messages from enrolled agents only (agent onboarding phase 5) ([#313](https://www.github.com/asbjorjo/VeloTimer/issues/313)) ([8037e11](https://www.github.com/asbjorjo/VeloTimer/commit/8037e11e2d62d1a9f708d119c14bd36f6321b51e))
* **timing:** add admin loop health API, client and BFF routes ([#166](https://www.github.com/asbjorjo/VeloTimer/issues/166)) ([cc6e851](https://www.github.com/asbjorjo/VeloTimer/commit/cc6e8516582ec7c0f85db253660e8c4dafeb8d18))
* **timing:** add loop health gauges and runbook ([#165](https://www.github.com/asbjorjo/VeloTimer/issues/165)) ([d311147](https://www.github.com/asbjorjo/VeloTimer/commit/d3111473b853ebc653b6d0ffa3ea2e3011dcdbdb))
* **timing:** emit ownership changes through transactional outbox ([bbd48c8](https://www.github.com/asbjorjo/VeloTimer/commit/bbd48c8736f70073848e838faba3a9708f694d7f))
* **timing:** enroll agents and issue scoped Service Bus tokens (agent onboarding phase 2) ([#310](https://www.github.com/asbjorjo/VeloTimer/issues/310)) ([30e990e](https://www.github.com/asbjorjo/VeloTimer/commit/30e990e20868285e76e2c2519271b381510192ba))
* **timing:** expose transponder last-seen timestamps ([b20e9c1](https://www.github.com/asbjorjo/VeloTimer/commit/b20e9c1c6a298e2b9aa1c8de60e3167a2ddc524e))
* **timing:** paginate transponder management server-side ([ee1e721](https://www.github.com/asbjorjo/VeloTimer/commit/ee1e72127e9c2d0a9ec967a475a2e92aab4dd985))
* **timing:** reconcile per-agent control subscriptions (agent onboarding phase 3) ([#311](https://www.github.com/asbjorjo/VeloTimer/issues/311)) ([84c4259](https://www.github.com/asbjorjo/VeloTimer/commit/84c4259725fe4ec04fc3dad992eddb3a54122d1c))
* **timing:** record passings as idempotent facts with an outbox event (replay-safe Phase 1) ([#138](https://www.github.com/asbjorjo/VeloTimer/issues/138)) ([a234f13](https://www.github.com/asbjorjo/VeloTimer/commit/a234f13c90d73c77d6710631cf38944885114a4e))
* **timing:** register agents and gate agent messages (agent onboarding phase 1) ([#309](https://www.github.com/asbjorjo/VeloTimer/issues/309)) ([ef11878](https://www.github.com/asbjorjo/VeloTimer/commit/ef118785e7c76c2f96c2e1bd65d4f005d7c497a8))
* **timing:** route passing replays through a session-free replay lane ([#305](https://www.github.com/asbjorjo/VeloTimer/issues/305)) ([02f8a95](https://www.github.com/asbjorjo/VeloTimer/commit/02f8a95976dd6fdb0c53cc9eee7965b75dccd3b5))
* **timing:** store loop status history and passing signal values ([#164](https://www.github.com/asbjorjo/VeloTimer/issues/164)) ([773b5da](https://www.github.com/asbjorjo/VeloTimer/commit/773b5da0bbbf2f2ddbd8033d4b6c0d6c79485d94))
* **transponders:** add column filtering and sorting ([03eb8df](https://www.github.com/asbjorjo/VeloTimer/commit/03eb8dfe5ac858df014e3897a2759e772a169308))
* **transponders:** add ownership-scoped status pages ([74b2cb8](https://www.github.com/asbjorjo/VeloTimer/commit/74b2cb80e1be135fa68a6db8ddd19674a51e60cc))
* **transponders:** use server-side MudDataGrid ([1ea4a81](https://www.github.com/asbjorjo/VeloTimer/commit/1ea4a813cab24872ed4b3c7380f429d66da00321))
* **web:** show transponder last seen in administration ([303e73f](https://www.github.com/asbjorjo/VeloTimer/commit/303e73fa52bb7bfe6df9efadc883538f9aaba3ae))
* **webui:** add a user-facing What's new list to About VeloTime ([#242](https://www.github.com/asbjorjo/VeloTimer/issues/242)) ([bbb989f](https://www.github.com/asbjorjo/VeloTimer/commit/bbb989f63500fdcd80a1e57d038f3175fc1a9709))
* **webui:** add admin loop health pages with charts ([#167](https://www.github.com/asbjorjo/VeloTimer/issues/167)) ([5971853](https://www.github.com/asbjorjo/VeloTimer/commit/5971853c168d11abdbeca04e1ba3fcd55bdf1902))
* **webui:** add cookie consent policy, Privacy page and a disabled consent banner ([#197](https://www.github.com/asbjorjo/VeloTimer/issues/197)) ([a914794](https://www.github.com/asbjorjo/VeloTimer/commit/a914794ec27a3f32ebe2b3efd14aa4df89299ef3))
* **webui:** add rider session pages on the shared components ([#185](https://www.github.com/asbjorjo/VeloTimer/issues/185)) ([ed20739](https://www.github.com/asbjorjo/VeloTimer/commit/ed20739af9a5caac7bd888e9f25d48980bd6c4a0))
* **webui:** basic info screens without JavaScript at /display/{slug}/basic ([#215](https://www.github.com/asbjorjo/VeloTimer/issues/215)) ([bc886b3](https://www.github.com/asbjorjo/VeloTimer/commit/bc886b3e4739d6ef144bfe3d455ff01e9087fdaa))
* **webui:** download riding sessions as FIT and TCX files ([#240](https://www.github.com/asbjorjo/VeloTimer/issues/240)) ([4e4081e](https://www.github.com/asbjorjo/VeloTimer/commit/4e4081e0a85097e8e5a903bbd80f1e08ba534cdb))
* **webui:** expandable session sets with their chart and results ([#250](https://www.github.com/asbjorjo/VeloTimer/issues/250)) ([b57f685](https://www.github.com/asbjorjo/VeloTimer/commit/b57f685e3a96d9308f110d0a0e4eaf637c8c76c9))
* **webui:** improve app bar profile and language controls ([4a183b8](https://www.github.com/asbjorjo/VeloTimer/commit/4a183b82cb5d81db8ff3a7bc6be30e7f52dde17f))
* **webui:** list statistics items lap first, then by increasing distance ([#202](https://www.github.com/asbjorjo/VeloTimer/issues/202)) ([13255c0](https://www.github.com/asbjorjo/VeloTimer/commit/13255c069fe4d9cf8d65111828f083be6378e1d9))
* **webui:** live page with lap times and spoken pacing callouts ([#255](https://www.github.com/asbjorjo/VeloTimer/issues/255)) ([a82aa71](https://www.github.com/asbjorjo/VeloTimer/commit/a82aa714442c5e1895e76eabf6b4dd055c2cde02))
* **webui:** localize data grid pager ([6f832a5](https://www.github.com/asbjorjo/VeloTimer/commit/6f832a51b37b610f3e89c3e4d7827d8f6d7f9903))
* **webui:** move auth actions to top bar ([832bd1f](https://www.github.com/asbjorjo/VeloTimer/commit/832bd1f4ec757f44decee3266cd6a1e55bf4c54f))
* **webui:** move linked accounts to the Account Security tab ([#285](https://www.github.com/asbjorjo/VeloTimer/issues/285)) ([5de1bc3](https://www.github.com/asbjorjo/VeloTimer/commit/5de1bc30ea5f53fdeb7c9aac112693b9fb27d059))
* **webui:** rank today's riders by lap count or distance on Today ([#244](https://www.github.com/asbjorjo/VeloTimer/issues/244)) ([b3d791e](https://www.github.com/asbjorjo/VeloTimer/commit/b3d791e6cb930460d5de4aead4bd6b22c58861b6))
* **webui:** rebuild the notification admin editor ([#192](https://www.github.com/asbjorjo/VeloTimer/issues/192)) ([3998e2a](https://www.github.com/asbjorjo/VeloTimer/commit/3998e2abf1fb305b3bf6f6ea8dac01f81d4e4ff2))
* **webui:** redesign phase 4, rider area and home facility ([#189](https://www.github.com/asbjorjo/VeloTimer/issues/189)) ([470f069](https://www.github.com/asbjorjo/VeloTimer/commit/470f0699857d52be9a11b0d6bf7981efe058c02b))
* **webui:** redesign phase 5, admin area ([#191](https://www.github.com/asbjorjo/VeloTimer/issues/191)) ([307265a](https://www.github.com/asbjorjo/VeloTimer/commit/307265a21cc145c286e30a84398d0767b51bad58))
* **webui:** replace IDs in the admin UI with name pickers and labels ([#174](https://www.github.com/asbjorjo/VeloTimer/issues/174)) ([33f7eaf](https://www.github.com/asbjorjo/VeloTimer/commit/33f7eaf26a6955015f474ea4f44dbc43c452b65d))
* **webui:** restyle the language selector as an app bar pill menu ([#203](https://www.github.com/asbjorjo/VeloTimer/issues/203)) ([2023e15](https://www.github.com/asbjorjo/VeloTimer/commit/2023e15bf51fdff0440b9c6d291a7c81d0587bf6))
* **webui:** shared page, table and state components (redesign phase 2) ([#183](https://www.github.com/asbjorjo/VeloTimer/issues/183)) ([a6f6bef](https://www.github.com/asbjorjo/VeloTimer/commit/a6f6bef1117f14fcffa081d8d1f0db3cdb746eef))
* **webui:** show application version on about page ([2ec17f8](https://www.github.com/asbjorjo/VeloTimer/commit/2ec17f8cd33de642edc738b54a01cb254f31208b))
* **webui:** show distances over 10 km in kilometres ([#274](https://www.github.com/asbjorjo/VeloTimer/issues/274)) ([bacb17d](https://www.github.com/asbjorjo/VeloTimer/commit/bacb17d9dae06f655ea0002dca78e1b1d9fdd9fe))
* **webui:** show distances over 100 km without decimals ([#280](https://www.github.com/asbjorjo/VeloTimer/issues/280)) ([16277d3](https://www.github.com/asbjorjo/VeloTimer/commit/16277d39865df2a9aa0d14a62301bba5d5816924))
* **webui:** show today's most laps as a tile in Today's best ([#245](https://www.github.com/asbjorjo/VeloTimer/issues/245)) ([cd1b0f1](https://www.github.com/asbjorjo/VeloTimer/commit/cd1b0f1f4a768685a48af2db83e97b6745f4aa49))
* **webui:** show yesterday on Today until today has activity ([#259](https://www.github.com/asbjorjo/VeloTimer/issues/259)) ([5846c39](https://www.github.com/asbjorjo/VeloTimer/commit/5846c3938ac5e8a9edd7bd05db3277cbc9470a52))
* **webui:** statistics configuration history and backdated edits ([#322](https://www.github.com/asbjorjo/VeloTimer/issues/322)) ([04c26b2](https://www.github.com/asbjorjo/VeloTimer/commit/04c26b2e7a00ae7b78f4b0a195ca7f306164ddd5))
* **webui:** Today home, All results and Hall of Fame podium (redesign phase 3) ([#186](https://www.github.com/asbjorjo/VeloTimer/issues/186)) ([fe1b5cd](https://www.github.com/asbjorjo/VeloTimer/commit/fe1b5cda7a3bb767fe6aa5348cbd61e03b0261ae))
* **webui:** track-lines theme and three-area app shell (redesign phase 1) ([#181](https://www.github.com/asbjorjo/VeloTimer/issues/181)) ([b301270](https://www.github.com/asbjorjo/VeloTimer/commit/b30127056f50d1809090ba2764187cec520bb05e))

### Bug Fixes

* Add azure messaging traces ([7ee0d16](https://www.github.com/asbjorjo/VeloTimer/commit/7ee0d1655ed96747cac6a8f7ae3e8512dd1f199c))
* Add DNS SRV service discovery ([1f86abe](https://www.github.com/asbjorjo/VeloTimer/commit/1f86abef685f5c8e68a4d7040d70ee0e7c56a822))
* Add explicit filter for otel loggin ([81ab2c4](https://www.github.com/asbjorjo/VeloTimer/commit/81ab2c482732de1a2f6b398742da8eef68499b33))
* Add forwarded headers from gateway ([bca0b8c](https://www.github.com/asbjorjo/VeloTimer/commit/bca0b8c6e6a3a5efe0578eda76cc11312e139485))
* Add generated API spec ([118e869](https://www.github.com/asbjorjo/VeloTimer/commit/118e8698fc3a671d6e1b2dc75c8f7f054a6e1a23))
* Add keycloak reference to services in apphost ([b5290e9](https://www.github.com/asbjorjo/VeloTimer/commit/b5290e94ad76153d6d77ce53820eca1557d92b96))
* Add logging to otlp ([c5dd92d](https://www.github.com/asbjorjo/VeloTimer/commit/c5dd92da5a67773cec861034ecc5452a78c7118d))
* Add package repository ([4f8a17f](https://www.github.com/asbjorjo/VeloTimer/commit/4f8a17fe30361335c1681640045f8162615ba860))
* Add subscription filters ([717d554](https://www.github.com/asbjorjo/VeloTimer/commit/717d554ba623fdbfb1477d38c20d9892e1cce214))
* Add suffic for dns srv service discovery ([ff15a1b](https://www.github.com/asbjorjo/VeloTimer/commit/ff15a1b147f1b4f6620b318def28259653068679))
* Add version to project ([fef4eab](https://www.github.com/asbjorjo/VeloTimer/commit/fef4eab2902c0337cc23f43d1bebfa0a1f086eef))
* Align package versions ([10d9694](https://www.github.com/asbjorjo/VeloTimer/commit/10d969425c845f4eaf04501982123edb2876a367))
* Align versions ([bec037f](https://www.github.com/asbjorjo/VeloTimer/commit/bec037f08f61d36179f77aa3f343d2ea7a5f8271))
* Apply https to development ([4c01816](https://www.github.com/asbjorjo/VeloTimer/commit/4c01816a3d06fd966bb2d089130c08f3ff12f542))
* Bump version ([dde23fb](https://www.github.com/asbjorjo/VeloTimer/commit/dde23fb9cb172ed264f11c8c30f46869147e08c4))
* Conflict ([98c3834](https://www.github.com/asbjorjo/VeloTimer/commit/98c383488aee3c230ac74352ffa73874729fe87c))
* Conflict ([f953577](https://www.github.com/asbjorjo/VeloTimer/commit/f95357761015e9dde5f8d636eef6cff77e9bba1b))
* Container image and do not build test as container ([c5b86a8](https://www.github.com/asbjorjo/VeloTimer/commit/c5b86a8a1b0c3a86f6c1ec48cabaf373c95fbe84))
* Correct URL for login/out ([e6ca92e](https://www.github.com/asbjorjo/VeloTimer/commit/e6ca92efb197962bb0456fdeb3beae8b74822b8e))
* Desperate times ([786b688](https://www.github.com/asbjorjo/VeloTimer/commit/786b6882ef8a2ccffe8365ad0b4e8c0972d4ba3e))
* Do not call addopentelemetry to register meters and sources ([c1f82d0](https://www.github.com/asbjorjo/VeloTimer/commit/c1f82d0d168bb69e56a28e7bec2b3c5de379f57e))
* Do not include API assets in client ([9239a0f](https://www.github.com/asbjorjo/VeloTimer/commit/9239a0f27f2e67717af72c50beea09099222e142))
* Do not publish test projects ([3590a95](https://www.github.com/asbjorjo/VeloTimer/commit/3590a95f9c9ae3c5caf52b7432cecf16bb75d350))
* Do not use --include-symbols ([3450426](https://www.github.com/asbjorjo/VeloTimer/commit/3450426463e3b6aaf95bac5f2b922a1f486b7475))
* Drop ContainerRegistry from publish command ([e2c55f9](https://www.github.com/asbjorjo/VeloTimer/commit/e2c55f94ad21df4d8e1c96e65faeeaaebb37b138))
* Enable all sorts of endpoint resulotion ([cbd4e72](https://www.github.com/asbjorjo/VeloTimer/commit/cbd4e72dc422836afcb19346703822efd173994d))
* Enable provisioning for agent ([64f5fcf](https://www.github.com/asbjorjo/VeloTimer/commit/64f5fcfa8a4418757db4e80e2bf784950a89a07a))
* Enable topology provisioning for all modules ([d89f741](https://www.github.com/asbjorjo/VeloTimer/commit/d89f7412bb13a7d8ab9245d8d33b49e1e1a98de2))
* Force build ([2724ff7](https://www.github.com/asbjorjo/VeloTimer/commit/2724ff711d251cfd475dde4d0f3419ea787e918c))
* Force build ([017efe6](https://www.github.com/asbjorjo/VeloTimer/commit/017efe6f6b72485b98ce47b1d2917f24c76623be))
* force rebuild ([9d032f1](https://www.github.com/asbjorjo/VeloTimer/commit/9d032f1ad1a48e31308464ae8f538a4244cc305c))
* Interceptor can go when instrumenting servicebus ([23e86d5](https://www.github.com/asbjorjo/VeloTimer/commit/23e86d5343cc234ce939d05aecbd0179c8d6e87f))
* Just force scheme to https ([d2b044b](https://www.github.com/asbjorjo/VeloTimer/commit/d2b044b2f1571d37b8bff0ae67588f09f5f6ab67))
* Just go back to defaults ([8d61cb7](https://www.github.com/asbjorjo/VeloTimer/commit/8d61cb7c1a6ad9aca8d87e923c95f48fda7c5006))
* Just use OpenAPI project reference.... ([b6e6189](https://www.github.com/asbjorjo/VeloTimer/commit/b6e6189bb82f7fb951fc716afcd8591c93cc31cf))
* Mockup some UI things ([c21346c](https://www.github.com/asbjorjo/VeloTimer/commit/c21346ca14981c9ae2e11a81f7fc4892469e9857))
* Move migration history to ef schema ([db3e856](https://www.github.com/asbjorjo/VeloTimer/commit/db3e856ba87f90c1d018e1639aad6911aca19141))
* Prefix service name with velotime ([82f87b9](https://www.github.com/asbjorjo/VeloTimer/commit/82f87b918ee44f8b82f96318c164affd7ceddbbd))
* Re-run migrations ([9ec6bf7](https://www.github.com/asbjorjo/VeloTimer/commit/9ec6bf74298e1c042bf62555b00ed15e64233f28))
* Remove -test suffix from messaging topics ([f07379e](https://www.github.com/asbjorjo/VeloTimer/commit/f07379e0d41cb63a6afc2098d87db9a2f880f4fb))
* Remove adding otel exporter to logging ([3536d3b](https://www.github.com/asbjorjo/VeloTimer/commit/3536d3b23cd30d3e78c843fa45ce131f304664da))
* Remove DNS SRV service discovery ([a5788ff](https://www.github.com/asbjorjo/VeloTimer/commit/a5788ff47003cd18324c48942e34eb40553192e9))
* Remove explicit filter for otel logs ([26955df](https://www.github.com/asbjorjo/VeloTimer/commit/26955dfe23d5bb87b6d412faed31ae55018486f5))
* Remove unused import ([ed273af](https://www.github.com/asbjorjo/VeloTimer/commit/ed273aff6e4ee6cc3d8cda8797bb957805998b48))
* Required for something ([7c0812d](https://www.github.com/asbjorjo/VeloTimer/commit/7c0812dc43da5a6bbaceb63c8d9f145409fca37c))
* Required for something ([d2ccb94](https://www.github.com/asbjorjo/VeloTimer/commit/d2ccb94b375db59b9ef40d1128b9f3512aed8fd3))
* reset agent version ([c3b7938](https://www.github.com/asbjorjo/VeloTimer/commit/c3b7938b2e613c53effc4d080bc8c3604fc4237e))
* See if publish runs ([5fb53e4](https://www.github.com/asbjorjo/VeloTimer/commit/5fb53e4369ce331a999d5931580d20e677a616f1))
* Send token with API requests ([a832b05](https://www.github.com/asbjorjo/VeloTimer/commit/a832b0557c339cd8416c731d33932656b758d383))
* Set authority explicitly outside development ([7e2acfc](https://www.github.com/asbjorjo/VeloTimer/commit/7e2acfc01a3714c2fd63f4867977a5aaa833f328))
* Set container image names ([88b9803](https://www.github.com/asbjorjo/VeloTimer/commit/88b9803c570167f8b75f6ff9d47e9675f5f29988))
* Switch all to aspnet base image ([cf9b6da](https://www.github.com/asbjorjo/VeloTimer/commit/cf9b6da3b7f573965c113327ea4babc9ed198f83))
* Tag all images with version ([b223691](https://www.github.com/asbjorjo/VeloTimer/commit/b22369105bd1fbb1d9f2e6bd23d70042326b1492))
* Token endpoint ([510aa67](https://www.github.com/asbjorjo/VeloTimer/commit/510aa67bae7158e0b013e0037df88aa8e4460b7b))
* Try explicit config of log export ([369bd1d](https://www.github.com/asbjorjo/VeloTimer/commit/369bd1d99de22dd8725b19bc125c5335db5d7993))
* Try to change order of otel registrations ([0ca8c25](https://www.github.com/asbjorjo/VeloTimer/commit/0ca8c253367af2941f4e6bec07bb827660f708b8))
* Update container base image to use alpine variant ([22d19cb](https://www.github.com/asbjorjo/VeloTimer/commit/22d19cbf98722e26e7cc567fcacf1fe08392856d))
* Update container base image to use alpine variant ([e37d678](https://www.github.com/asbjorjo/VeloTimer/commit/e37d6784c709d55d8e31194eb72157ab42e1378b))
* Update project file for container configuration ([9589900](https://www.github.com/asbjorjo/VeloTimer/commit/9589900a276a9929d7736d6e6de2527cb9f270c6))
* Update project file for container settings and globalization ([ba2c5a4](https://www.github.com/asbjorjo/VeloTimer/commit/ba2c5a4569913873467a324062e2acef706a7b9a))
* Use correct method to get facility ([a83e22d](https://www.github.com/asbjorjo/VeloTimer/commit/a83e22d4bc719a0a2e733581fa69d8e5c3ce6452))
* Use duende things, not keycloak ([6e4aef7](https://www.github.com/asbjorjo/VeloTimer/commit/6e4aef781533e0eba7c3fc4103671dcc12fc3075))
* Use http for internal services ([fe1854c](https://www.github.com/asbjorjo/VeloTimer/commit/fe1854cd62acc338daf69faefb5d3a4721ed60ef))
* Use snake case at runtime ([a15c2d1](https://www.github.com/asbjorjo/VeloTimer/commit/a15c2d1413b1f2a2ff063de53d1b64622c7ef7c8))
* Where to push images ([2701ebe](https://www.github.com/asbjorjo/VeloTimer/commit/2701ebe24c94b297451e9bbd5e478d30b44bcb65))
* Wrong case in filename ([06cccf3](https://www.github.com/asbjorjo/VeloTimer/commit/06cccf33539b110350b3ab6697c3ca9315936ed6))
* **access:** read the user directory with the frontend service account ([#234](https://www.github.com/asbjorjo/VeloTimer/issues/234)) ([d4dd9b4](https://www.github.com/asbjorjo/VeloTimer/commit/d4dd9b4ddd856226c0ea2819cb2c8d1828709557))
* **agent:** make agent messaging resilient to Service Bus outages ([#116](https://www.github.com/asbjorjo/VeloTimer/issues/116)) ([5cc9b00](https://www.github.com/asbjorjo/VeloTimer/commit/5cc9b000c844b7383a6fcbfadc92ae19d8cc56eb))
* **agent:** reference EF Core directly so agents ship the version they compile against ([#198](https://www.github.com/asbjorjo/VeloTimer/issues/198)) ([50b1400](https://www.github.com/asbjorjo/VeloTimer/commit/50b14002518201f4a268a85d0b97c8c908a95892))
* **agent:** use the aspnet base image for agent containers ([#196](https://www.github.com/asbjorjo/VeloTimer/issues/196)) ([c787221](https://www.github.com/asbjorjo/VeloTimer/commit/c7872217321c6a81d89c0d4bc0394b6fe160fd31))
* **build:** align Ui.Tokens version with the other projects ([#228](https://www.github.com/asbjorjo/VeloTimer/issues/228)) ([0b97aff](https://www.github.com/asbjorjo/VeloTimer/commit/0b97aff8140ebd803b4bf9f5b4ef78d3f5a40d1d))
* **cache:** merge backend cache corrections into v2 ([3939625](https://www.github.com/asbjorjo/VeloTimer/commit/393962576c560d365b80af9986ca7beba7c710d4))
* **cache:** unify backend invalidation and correct cache behavior ([1e83754](https://www.github.com/asbjorjo/VeloTimer/commit/1e83754f2188c62a2507c06c27725156b0d4bb89))
* **chart:** add facilities API service mapping to stats ([2c43b90](https://www.github.com/asbjorjo/VeloTimer/commit/2c43b90e204b7f27877214aaebd43f4890f7014f))
* **charts:** give module APIs http endpoints for reference checks ([#200](https://www.github.com/asbjorjo/VeloTimer/issues/200)) ([d677696](https://www.github.com/asbjorjo/VeloTimer/commit/d677696ed403c909de5bf35a3bc8311b1ce04952))
* **charts:** run bootstrap as a hook after schema migrations ([#232](https://www.github.com/asbjorjo/VeloTimer/issues/232)) ([d7ce8d9](https://www.github.com/asbjorjo/VeloTimer/commit/d7ce8d95bd3b8f5c449d36240a3540a6749c1d88))
* **ci:** pass repository secrets to the development publish workflow ([#271](https://www.github.com/asbjorjo/VeloTimer/issues/271)) ([fe8e68d](https://www.github.com/asbjorjo/VeloTimer/commit/fe8e68d9811fc3f5648c2d71d73ed8a8da376c5a))
* **ci:** rank a release above its prereleases in the version check ([#334](https://www.github.com/asbjorjo/VeloTimer/issues/334)) ([0de1251](https://www.github.com/asbjorjo/VeloTimer/commit/0de125111b852e1c93f3e490d3f9e3482afa65e5))
* **ci:** repair Charts CI and Development Release on v2 ([#134](https://www.github.com/asbjorjo/VeloTimer/issues/134)) ([4efebce](https://www.github.com/asbjorjo/VeloTimer/commit/4efebcefe919877633c293351de56ef7f7ccc4e1))
* **displays:** align displays project versions with the release ([#212](https://www.github.com/asbjorjo/VeloTimer/issues/212)) ([61f7116](https://www.github.com/asbjorjo/VeloTimer/commit/61f7116f2d5a3386f7444e19a116f0cd2e13c4b9))
* **displays:** use the shared distance rule and full-width headings on info screens ([#319](https://www.github.com/asbjorjo/VeloTimer/issues/319)) ([e57bf8c](https://www.github.com/asbjorjo/VeloTimer/commit/e57bf8ca107e93694594aa4a9a406bf802405f8c))
* **facilities:** start immediate timing links on the whole minute ([#204](https://www.github.com/asbjorjo/VeloTimer/issues/204)) ([63f5f99](https://www.github.com/asbjorjo/VeloTimer/commit/63f5f999cdba0e5fd1cf1e751038e903fc8195ea))
* **messaging:** batch outbox sends, add outbox backlog metrics, hold more rider sessions ([#287](https://www.github.com/asbjorjo/VeloTimer/issues/287)) ([66456e7](https://www.github.com/asbjorjo/VeloTimer/commit/66456e717ed4abdfd5f45e8640592989a2d61e6c))
* **messaging:** purge delivered outbox messages after an hour ([#294](https://www.github.com/asbjorjo/VeloTimer/issues/294)) ([8cfc63d](https://www.github.com/asbjorjo/VeloTimer/commit/8cfc63dda9be2857468db3d71fa9d532fc678ea1))
* **notifications:** import the published browser module from app root ([46e8dc0](https://www.github.com/asbjorjo/VeloTimer/commit/46e8dc07c84f3b359f77c6758b9775fe15f45374))
* **platform:** align the Export library version with the release ([#241](https://www.github.com/asbjorjo/VeloTimer/issues/241)) ([cb85178](https://www.github.com/asbjorjo/VeloTimer/commit/cb8517883309e6f602ebd3a5e624b690884d6d3f))
* **platform:** finish PostgreSQL 18 restrict and microsecond audits ([#275](https://www.github.com/asbjorjo/VeloTimer/issues/275)) ([15900a3](https://www.github.com/asbjorjo/VeloTimer/commit/15900a3ca8c8c188731c97e1b46ace05b7d56c14))
* **platform:** run integration tests in CI and fix what they expose ([#268](https://www.github.com/asbjorjo/VeloTimer/issues/268)) ([4ab63b7](https://www.github.com/asbjorjo/VeloTimer/commit/4ab63b7edccfd7fcae60326449f8b954f443dc4d))
* **statistics:** add required intermediate statistics points ([#125](https://www.github.com/asbjorjo/VeloTimer/issues/125)) ([c0f20a3](https://www.github.com/asbjorjo/VeloTimer/commit/c0f20a3a982cdd53c0f413b1377b2ab2ff8949c6))
* **statistics:** apply undated course point edits to all history ([#188](https://www.github.com/asbjorjo/VeloTimer/issues/188)) ([fd54aa6](https://www.github.com/asbjorjo/VeloTimer/commit/fd54aa69aea7ee1c09cfeefd3a588fc9dbbb02a3))
* **statistics:** cache facility and item keys for public result reads ([#317](https://www.github.com/asbjorjo/VeloTimer/issues/317)) ([6beb740](https://www.github.com/asbjorjo/VeloTimer/commit/6beb7404db155e8b533beaf454af79453e99f0ed))
* **statistics:** fast windowed leaderboards for info screens, stale panels over failures ([#289](https://www.github.com/asbjorjo/VeloTimer/issues/289)) ([444d9ad](https://www.github.com/asbjorjo/VeloTimer/commit/444d9add2684439fa076e4cd9693a1cd0ef8da39))
* **statistics:** get hall of fame using group by ([694c2fc](https://www.github.com/asbjorjo/VeloTimer/commit/694c2fceea0f49cb1cc4687933b874c361d6aec6))
* **statistics:** index-backed recompute claim and one replay request per transponder ([#333](https://www.github.com/asbjorjo/VeloTimer/issues/333)) ([c3740fb](https://www.github.com/asbjorjo/VeloTimer/commit/c3740fba1206b55cb1e0e4d01cb5e996a48b8b77))
* **statistics:** make the Hall of Fame index migration re-runnable ([#229](https://www.github.com/asbjorjo/VeloTimer/issues/229)) ([fd0c5d1](https://www.github.com/asbjorjo/VeloTimer/commit/fd0c5d1d6d330e4570c6f75592b9e1a7f027714c))
* **statistics:** probe leaderboards per rider and keep only lap counters per hour ([#291](https://www.github.com/asbjorjo/VeloTimer/issues/291)) ([c957307](https://www.github.com/asbjorjo/VeloTimer/commit/c95730717cc1150bd6373f271318e13bcb559f36))
* **statistics:** read all-time lap totals from trigger-kept running totals ([#283](https://www.github.com/asbjorjo/VeloTimer/issues/283)) ([ca86ce1](https://www.github.com/asbjorjo/VeloTimer/commit/ca86ce15c56d50a888f54b3511c51e40dedd0d32))
* **statistics:** read info screen latest results from a (facility, item, time) index ([#314](https://www.github.com/asbjorjo/VeloTimer/issues/314)) ([4b8895d](https://www.github.com/asbjorjo/VeloTimer/commit/4b8895d1cd377d02664c5508cd24596761062999))
* **statistics:** scope course config recomputes to the changed facility ([#223](https://www.github.com/asbjorjo/VeloTimer/issues/223)) ([bed9949](https://www.github.com/asbjorjo/VeloTimer/commit/bed9949d666278c183e52a58b761fa266ccd1cda))
* **statistics:** Simplify HOF query ([0ec2ffe](https://www.github.com/asbjorjo/VeloTimer/commit/0ec2ffecc4efd95f52a47f6d847563adc8e1792e))
* **statistics:** sorting direction for hof query ([1598daa](https://www.github.com/asbjorjo/VeloTimer/commit/1598daab858ebefb836682382233f420cb59c8c6))
* **statistics:** statistics start lookup for multi-segment items ([#123](https://www.github.com/asbjorjo/VeloTimer/issues/123)) ([4eb71c2](https://www.github.com/asbjorjo/VeloTimer/commit/4eb71c21f102080006c3ce2294cd74d1d281890d))
* **statistics:** tolerate a missing time_end index in the Hall of Fame migration ([#227](https://www.github.com/asbjorjo/VeloTimer/issues/227)) ([e97f232](https://www.github.com/asbjorjo/VeloTimer/commit/e97f23218a7efa96cd7e412c03197640f13bad82))
* **statistics:** undo hof query changes ([67318e7](https://www.github.com/asbjorjo/VeloTimer/commit/67318e76591a877782bfd699b9e872591a6a52d7))
* **timing:** resolve transponders by ProChip transponder type ([#146](https://www.github.com/asbjorjo/VeloTimer/issues/146)) ([fd7965a](https://www.github.com/asbjorjo/VeloTimer/commit/fd7965aff6724768976e437f56e830a02c0c3b0f))
* **ui:** remove login item from side menu ([0446357](https://www.github.com/asbjorjo/VeloTimer/commit/0446357777845b41a2a8aa4602149733085ca2de))
* **users-migration:** log and skip riders whose identity lookup fails ([2779a45](https://www.github.com/asbjorjo/VeloTimer/commit/2779a458ee4e5f1cf77532319efb33d23116d281))
* **users-migration:** make ownership and profile migration retry-safe ([2081b32](https://www.github.com/asbjorjo/VeloTimer/commit/2081b3207e9566bef03bb0287f7109ffdf922cbb))
* **users-migration:** normalize rider names before creating Keycloak users ([824130d](https://www.github.com/asbjorjo/VeloTimer/commit/824130d368b13e0f7fbfb6f783b92a17dcd13bd0))
* **webui:** cache preferences and isolate lookup snapshots ([175bf7e](https://www.github.com/asbjorjo/VeloTimer/commit/175bf7e3a3df80d31aadc84717ba496b66dae705))
* **webui:** cache statistics configurations in a serializable snapshot ([#172](https://www.github.com/asbjorjo/VeloTimer/issues/172)) ([8c98d41](https://www.github.com/asbjorjo/VeloTimer/commit/8c98d4180f9f2c256bd2736da0994fb71b4232a6))
* **webui:** deduplicate hall of fame selection requests ([223d936](https://www.github.com/asbjorjo/VeloTimer/commit/223d9368ddc3d3c131c49e938db74505596a8dfc))
* **webui:** derive public statistics selection from the URI ([8aaee9a](https://www.github.com/asbjorjo/VeloTimer/commit/8aaee9ad851b40b7e845d65cc2dee6a8f5cf05e3))
* **webui:** drop the slow last-30-days table from the front page ([#237](https://www.github.com/asbjorjo/VeloTimer/issues/237)) ([6e6c932](https://www.github.com/asbjorjo/VeloTimer/commit/6e6c932b8176de841f030d715ef9abe1a0b30886))
* **webui:** follow selected language for date and time formatting ([#115](https://www.github.com/asbjorjo/VeloTimer/issues/115)) ([d48eafe](https://www.github.com/asbjorjo/VeloTimer/commit/d48eafe2907c77650f3fdd01e342158312738533))
* **webui:** keep results speed and date readable on phones ([#288](https://www.github.com/asbjorjo/VeloTimer/issues/288)) ([b838248](https://www.github.com/asbjorjo/VeloTimer/commit/b838248dc1057b4284565a371b5e4e57cfb7ed27))
* **webui:** keep rider session tables inside the viewport ([#222](https://www.github.com/asbjorjo/VeloTimer/issues/222)) ([9d51e26](https://www.github.com/asbjorjo/VeloTimer/commit/9d51e26e46eb59fba67cc72ef3c9d3b0fd9ea3b3))
* **webui:** keep the timing point editor open across layout re-renders ([#201](https://www.github.com/asbjorjo/VeloTimer/issues/201)) ([445d092](https://www.github.com/asbjorjo/VeloTimer/commit/445d092f996f7211c1ba9b7d1c373313f3e61704))
* **webui:** leave invalid efforts out of the session speed chart ([#236](https://www.github.com/asbjorjo/VeloTimer/issues/236)) ([d053393](https://www.github.com/asbjorjo/VeloTimer/commit/d053393f4c25b6ba51501d32bfe315b1be8ea340))
* **webui:** list unassigned installations in the admin lookup ([#199](https://www.github.com/asbjorjo/VeloTimer/issues/199)) ([e308467](https://www.github.com/asbjorjo/VeloTimer/commit/e3084679e462e79626295a2cc59488ce6fe26fe2))
* **webui:** make Results app bar link navigate and dock admin rail beside content ([#230](https://www.github.com/asbjorjo/VeloTimer/issues/230)) ([7ead815](https://www.github.com/asbjorjo/VeloTimer/commit/7ead81592cbf2955b28813b98cca28adc4176e9a))
* **webui:** make the account menu open and keep the app bar usable on phones ([#211](https://www.github.com/asbjorjo/VeloTimer/issues/211)) ([53996f3](https://www.github.com/asbjorjo/VeloTimer/commit/53996f3a77a178077d77e25b3f6e04dde2dbc663))
* **webui:** merge isolated UI caching into v2 ([b796c42](https://www.github.com/asbjorjo/VeloTimer/commit/b796c423ff8b1d0d14ee3d39551791766695ad50))
* **webui:** merge login issuer correction into v2 ([f613190](https://www.github.com/asbjorjo/VeloTimer/commit/f613190d7574a83e8a5e79b46c463cbda365c58f))
* **webui:** omit null facility from hall of fame URLs ([06b29af](https://www.github.com/asbjorjo/VeloTimer/commit/06b29af4001b9d3359b0ae2e1a3a779a4595d567))
* **webui:** order Today's best results lap first using item distances ([#209](https://www.github.com/asbjorjo/VeloTimer/issues/209)) ([79a5171](https://www.github.com/asbjorjo/VeloTimer/commit/79a5171f916fb46c4c932e2fed5d963579383c58))
* **webui:** place pursuit lines mid-straight in the course layout drawing ([#246](https://www.github.com/asbjorjo/VeloTimer/issues/246)) ([33a94fb](https://www.github.com/asbjorjo/VeloTimer/commit/33a94fb9de069e83f1f62cceef3618e46f563db8))
* **webui:** preserve validated issuer in login tickets ([936b0cb](https://www.github.com/asbjorjo/VeloTimer/commit/936b0cbbdf7724294e661d8cb4e7a78d0578f91f))
* **webui:** reject protocol-relative login return URLs ([#135](https://www.github.com/asbjorjo/VeloTimer/issues/135)) ([556a008](https://www.github.com/asbjorjo/VeloTimer/commit/556a00895c958bc350f913b054a65e4d84c5c331))
* **webui:** show speed as the headline on the Hall of Fame lap podium ([#194](https://www.github.com/asbjorjo/VeloTimer/issues/194)) ([203845f](https://www.github.com/asbjorjo/VeloTimer/commit/203845f23b7723c386e9e9e4e31c6634df361ccd))
* **webui:** show today's fastest lap in the Today hero ([#195](https://www.github.com/asbjorjo/VeloTimer/issues/195)) ([0df4b13](https://www.github.com/asbjorjo/VeloTimer/commit/0df4b13def9c55c6bfd5a6b356cb37a5484d2759))
* **webui:** stop editor drawers getting stuck after clicking outside ([#248](https://www.github.com/asbjorjo/VeloTimer/issues/248)) ([5f9a351](https://www.github.com/asbjorjo/VeloTimer/commit/5f9a351ade8979c1c24f5a7b9a2d90744147c6bc))
* **webui:** strip line breaks from request paths in BFF failure logs ([#325](https://www.github.com/asbjorjo/VeloTimer/issues/325)) ([1de634d](https://www.github.com/asbjorjo/VeloTimer/commit/1de634d528e866fa45b8fe28dd37c52824af0a1a))
* **webui:** visible facilities for signed-out visitors and a disabled label for admins ([#281](https://www.github.com/asbjorjo/VeloTimer/issues/281)) ([96bd667](https://www.github.com/asbjorjo/VeloTimer/commit/96bd667bcba1d59ba960306cc2e2c847e25b43ff))

<a name="2.2.0"></a>
## [2.2.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.2.0) (2026-12-05)

### Features

* **platform:** release VeloTimer 2.2.0 ([#341](https://www.github.com/asbjorjo/VeloTimer/issues/341)) ([83e3ed4](https://www.github.com/asbjorjo/VeloTimer/commit/83e3ed4bc4e0c08354c3f96802335bb6cbba9901))

<a name="2.2.0-alpha.6"></a>
## [2.2.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.2.0-alpha.6) (2026-12-05)

### Features

* **facilities:** let facility admins switch live timing off ([#340](https://www.github.com/asbjorjo/VeloTimer/issues/340)) ([1e8db1c](https://www.github.com/asbjorjo/VeloTimer/commit/1e8db1c2c14841642918b71ba8658adb62b0796a))

<a name="2.2.0-alpha.5"></a>
## [2.2.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.2.0-alpha.5) (2026-12-05)

### Features

* **facilities:** expose facility list, layouts and course points to apps ([#339](https://www.github.com/asbjorjo/VeloTimer/issues/339)) ([57adde9](https://www.github.com/asbjorjo/VeloTimer/commit/57adde94108f95963dc13d5bbc8060bb8c942a35))

<a name="2.2.0-alpha.4"></a>
## [2.2.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.2.0-alpha.4) (2026-12-05)

### Features

* **statistics:** mark derny-paced times and leave them out of the Hall of Fame ([#337](https://www.github.com/asbjorjo/VeloTimer/issues/337)) ([06d57f6](https://www.github.com/asbjorjo/VeloTimer/commit/06d57f625a64b5a9610ba7fa8a90d81d92e342ba))

<a name="2.2.0-alpha.3"></a>
## [2.2.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.2.0-alpha.3) (2026-12-05)

### Features

* **notifications:** facility-scoped notices ([#336](https://www.github.com/asbjorjo/VeloTimer/issues/336)) ([12a2c31](https://www.github.com/asbjorjo/VeloTimer/commit/12a2c31e210ca4ed743e05eeeafbe1260b138438))

<a name="2.2.0-alpha.2"></a>
## [2.2.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.2.0-alpha.2) (2026-12-04)

### Features

* **statistics:** warn riders when their transponder battery may be low ([#335](https://www.github.com/asbjorjo/VeloTimer/issues/335)) ([b63974c](https://www.github.com/asbjorjo/VeloTimer/commit/b63974c48026e2185f51c244b699968381b1a4b1))

<a name="2.2.0-alpha.1"></a>
## [2.2.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.2.0-alpha.1) (2026-12-04)

### Bug Fixes

* **statistics:** index-backed recompute claim and one replay request per transponder ([#333](https://www.github.com/asbjorjo/VeloTimer/issues/333)) ([c3740fb](https://www.github.com/asbjorjo/VeloTimer/commit/c3740fba1206b55cb1e0e4d01cb5e996a48b8b77))

<a name="2.2.0-alpha.0"></a>
## [2.2.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.2.0-alpha.0) (2026-12-04)

### Features

* Add authentication to modules ([89b9df6](https://www.github.com/asbjorjo/VeloTimer/commit/89b9df66b7d9f1bb5ab2a012e03a728ebea1cc7d))
* Add basic functionality to modules for timing, statistics and facility setup ([ff5ec1f](https://www.github.com/asbjorjo/VeloTimer/commit/ff5ec1f5c9471c39e5b468cf3ebb04572ad493ab))
* Add client for keycloak account API ([9525e8f](https://www.github.com/asbjorjo/VeloTimer/commit/9525e8ff1b4214b67a6949537af290d297371b48))
* Add docker support to api host ([9117bd2](https://www.github.com/asbjorjo/VeloTimer/commit/9117bd247c9ab88883712320031edc84b89c913d))
* add time-bound timing associations and event-time resolution ([#117](https://www.github.com/asbjorjo/VeloTimer/issues/117)) ([77a0425](https://www.github.com/asbjorjo/VeloTimer/commit/77a042506fe7f40efef4c1f8bb37f5fd86e2fc7f))
* Allow unlinking providers ([ae38565](https://www.github.com/asbjorjo/VeloTimer/commit/ae38565f05a36240904b3e42b7aa557daff130da))
* Auto-generate all clients on build ([c889c91](https://www.github.com/asbjorjo/VeloTimer/commit/c889c91501b3687031ac7a9497f3aa9f02de11e6))
* Auto-generate API client ([abcd444](https://www.github.com/asbjorjo/VeloTimer/commit/abcd44443f08e573241b614e2ec1371a0c2c76e8))
* Extend token expiration duration to 7 days ([22b47e4](https://www.github.com/asbjorjo/VeloTimer/commit/22b47e4c8617e0a344caac1e25a58c8abf558257))
* frontend localization and Profiles preferences ([#110](https://www.github.com/asbjorjo/VeloTimer/issues/110)) ([a5a80f1](https://www.github.com/asbjorjo/VeloTimer/commit/a5a80f14b04af4077b8bce7444b4254ff6e217bb))
* Generate OpenAPI specs at build ([d9cf32f](https://www.github.com/asbjorjo/VeloTimer/commit/d9cf32ff293a0d444385f190384e7774361770d1))
* Pass kc_action for application initiated actions ([6374fc2](https://www.github.com/asbjorjo/VeloTimer/commit/6374fc275448f2ddff5e5f4d14c5314a8761a56e))
* Try to add link for social providers on account ([8adda6a](https://www.github.com/asbjorjo/VeloTimer/commit/8adda6a79da004b5c3f239fecde049d411f8f80a))
* User Duende library for token handling ([c1f070e](https://www.github.com/asbjorjo/VeloTimer/commit/c1f070e5e42ed2e221eca49698980ed77450ce34))
* **access:** let managers grant directly to existing users ([#260](https://www.github.com/asbjorjo/VeloTimer/issues/260)) ([e61813b](https://www.github.com/asbjorjo/VeloTimer/commit/e61813bcd91449e3331bc44cae9ee01035e57709))
* **access:** let platform admins coach any rider without an invite ([#306](https://www.github.com/asbjorjo/VeloTimer/issues/306)) ([56feda9](https://www.github.com/asbjorjo/VeloTimer/commit/56feda986c9bd0c30d49a291be67971dd2002a7f))
* **access:** personal access tokens for live lap times (live feed phase 5) ([#284](https://www.github.com/asbjorjo/VeloTimer/issues/284)) ([e777f0c](https://www.github.com/asbjorjo/VeloTimer/commit/e777f0c4b0ef81e415ccadd7e17263506061b1a4))
* **access:** replace Keycloak roles with Access grants (access phases 1-4) ([#218](https://www.github.com/asbjorjo/VeloTimer/issues/218)) ([0256203](https://www.github.com/asbjorjo/VeloTimer/commit/02562032dd7d0faada0a1c6e4783c3773b2d3718))
* **agent:** add a Docker Compose deployment for the legacy agent ([#205](https://www.github.com/asbjorjo/VeloTimer/issues/205)) ([47eeb29](https://www.github.com/asbjorjo/VeloTimer/commit/47eeb29fdc099010159a8eb7c3898e0f48d5467e))
* **agent:** add deterministic UUIDv5 passing ID helper and hardware passing ID ([#143](https://www.github.com/asbjorjo/VeloTimer/issues/143)) ([3c41196](https://www.github.com/asbjorjo/VeloTimer/commit/3c411963952c6746515948ebddde20940d1ec45a))
* **agent:** add optional loop status and passing signal fields ([#156](https://www.github.com/asbjorjo/VeloTimer/issues/156)) ([09e4aaf](https://www.github.com/asbjorjo/VeloTimer/commit/09e4aafb1d276c5f82d00a360fede298cd0752e0))
* **agent:** add VeloTimer v1 legacy replay agent ([#173](https://www.github.com/asbjorjo/VeloTimer/issues/173)) ([e9fcf64](https://www.github.com/asbjorjo/VeloTimer/commit/e9fcf64508eb4461f462fe0c7b787c251a01f14f))
* **agent:** enroll agents and connect with refreshed Service Bus tokens ([#312](https://www.github.com/asbjorjo/VeloTimer/issues/312)) ([40023d2](https://www.github.com/asbjorjo/VeloTimer/commit/40023d2057a7beea20d841b242a93c24f1a1fd86))
* **agent:** passing replay phase 1, agent capability reports and control topic ([#157](https://www.github.com/asbjorjo/VeloTimer/issues/157)) ([8705dd2](https://www.github.com/asbjorjo/VeloTimer/commit/8705dd2a32b2354cdb57500a16778239bd9ca86b))
* **agent:** passing replay phase 2, AgentStore replays end to end ([#163](https://www.github.com/asbjorjo/VeloTimer/issues/163)) ([a8629ca](https://www.github.com/asbjorjo/VeloTimer/commit/a8629ca5ecb62e0708c6954f3ce68e5dd01935dc))
* **agent:** passing replay phase 3, replays from the timing source ([#169](https://www.github.com/asbjorjo/VeloTimer/issues/169)) ([1a021ba](https://www.github.com/asbjorjo/VeloTimer/commit/1a021ba99cceea3454d921133a0deb886d17c68c))
* **agent:** reject passing replays while the agent is paused ([#170](https://www.github.com/asbjorjo/VeloTimer/issues/170)) ([3d5cb28](https://www.github.com/asbjorjo/VeloTimer/commit/3d5cb28e5ec488d98191e0464bc60502fdc37ba3))
* **agent:** report source loss, timeouts and rejected records in source replays ([#171](https://www.github.com/asbjorjo/VeloTimer/issues/171)) ([64a14ae](https://www.github.com/asbjorjo/VeloTimer/commit/64a14ae591d11a9f509370326e84ff39cc032193))
* **agents:** add add-ef-migration skill ([1882089](https://www.github.com/asbjorjo/VeloTimer/commit/188208930f2860f7070cf5e7d678160ffcc35e35))
* **agents:** add add-message-event skill ([3df5740](https://www.github.com/asbjorjo/VeloTimer/commit/3df5740c6acb0412902b13fb5ab5fdaed21aafb4))
* **agents:** add Planner agent for research notes and plans ([40fa9d8](https://www.github.com/asbjorjo/VeloTimer/commit/40fa9d8e900c901041a073080cc72df075cd07c1))
* **agents:** add run-and-verify-ui skill ([b10d541](https://www.github.com/asbjorjo/VeloTimer/commit/b10d5419dc722657b220fc7ddd0c580121f141b2))
* **agents:** add run-tests-locally skill with PostgreSQL helper ([8d7f8e1](https://www.github.com/asbjorjo/VeloTimer/commit/8d7f8e19d0e46cb46e8cc2defc5b1429b8cf5be5))
* **agents:** add update-api-contract skill ([552be90](https://www.github.com/asbjorjo/VeloTimer/commit/552be90f5c1c7a8ff6683100bf622b727e0d7ade))
* **agents:** add validate-charts skill ([df3c955](https://www.github.com/asbjorjo/VeloTimer/commit/df3c955ee9603851a857f98fa28080d7e04d7ce4))
* **agents:** load repository instructions and specialists in Claude Code ([6c2dac2](https://www.github.com/asbjorjo/VeloTimer/commit/6c2dac2fcd3416b2971fc9f339cc36c423eb3c24))
* **cache:** add phase-three versioned module caching ([#113](https://www.github.com/asbjorjo/VeloTimer/issues/113)) ([829b5cd](https://www.github.com/asbjorjo/VeloTimer/commit/829b5cd2abd52619789723713734680691b31c71))
* **charts:** let clusters set processor session slots ([#301](https://www.github.com/asbjorjo/VeloTimer/issues/301)) ([584f2d0](https://www.github.com/asbjorjo/VeloTimer/commit/584f2d0d69750feae6d64f6995aca974c3340394))
* **charts:** roll out services without losing their API backend ([#303](https://www.github.com/asbjorjo/VeloTimer/issues/303)) ([f04da41](https://www.github.com/asbjorjo/VeloTimer/commit/f04da4168c6b59aba6739ee048f95169a0e3683f))
* **charts:** run schema migrations as release hooks ([b7c027c](https://www.github.com/asbjorjo/VeloTimer/commit/b7c027c801dfe1fb3d6c6a5a3523651571343d56))
* **charts:** scale replay processors to zero with KEDA ([#307](https://www.github.com/asbjorjo/VeloTimer/issues/307)) ([fd7221b](https://www.github.com/asbjorjo/VeloTimer/commit/fd7221be19e81912d6573956ca891a325c9adbb7))
* **ci:** release stable versions from master ([#320](https://www.github.com/asbjorjo/VeloTimer/issues/320)) ([dc96c1a](https://www.github.com/asbjorjo/VeloTimer/commit/dc96c1a8ecab7810d947b3e9d2adf67834bca789))
* **displays:** add a result threshold to info screen result panels ([#315](https://www.github.com/asbjorjo/VeloTimer/issues/315)) ([01187b2](https://www.github.com/asbjorjo/VeloTimer/commit/01187b24a98fa3f493558694576eecdea2c5b511))
* **displays:** add start and end times to custom display periods ([#239](https://www.github.com/asbjorjo/VeloTimer/issues/239)) ([07980d4](https://www.github.com/asbjorjo/VeloTimer/commit/07980d44832659f817e98b4054e531570cfc7545))
* **displays:** add the Displays service and Statistics info-screen reads ([#210](https://www.github.com/asbjorjo/VeloTimer/issues/210)) ([06faef6](https://www.github.com/asbjorjo/VeloTimer/commit/06faef603f4c880563fab87711e008228609b290))
* **displays:** info screens with live statistics, admin editor and dev seeds ([#214](https://www.github.com/asbjorjo/VeloTimer/issues/214)) ([00eb11b](https://www.github.com/asbjorjo/VeloTimer/commit/00eb11b0a44abf116c5d0c81aa7abb34168e6049))
* **displays:** let info screen panels hide their title bar ([#318](https://www.github.com/asbjorjo/VeloTimer/issues/318)) ([c33a0b0](https://www.github.com/asbjorjo/VeloTimer/commit/c33a0b0c4d211e527227a163b9afe5cdf444a474))
* **displays:** light or dark header and footer background on info screens ([#258](https://www.github.com/asbjorjo/VeloTimer/issues/258)) ([b54cb2f](https://www.github.com/asbjorjo/VeloTimer/commit/b54cb2f3dcc88b5694ec3fc76ce3a9eb2a5a3ba8))
* **displays:** show an inactive page while Info screens is off ([#276](https://www.github.com/asbjorjo/VeloTimer/issues/276)) ([7000626](https://www.github.com/asbjorjo/VeloTimer/commit/70006260a3f3aa3adca49300872b31109d63b9ed))
* **displays:** show the updated time on the left of the info screen footer ([#261](https://www.github.com/asbjorjo/VeloTimer/issues/261)) ([67f1ee9](https://www.github.com/asbjorjo/VeloTimer/commit/67f1ee9dfa6fa436c246b761b643e1559fcde439))
* **facilities:** add manual facility subscriptions (phase 1) ([#267](https://www.github.com/asbjorjo/VeloTimer/issues/267)) ([d331f7d](https://www.github.com/asbjorjo/VeloTimer/commit/d331f7d46a96888d39a219ed462a3a4cfd1c8689))
* **facilities:** give each facility its own time zone ([#226](https://www.github.com/asbjorjo/VeloTimer/issues/226)) ([77cf455](https://www.github.com/asbjorjo/VeloTimer/commit/77cf455371c06cb23e5b0f58a1b0ffc28c992701))
* **facilities:** time-bound course layouts and config change recompute (replay-safe Phase 3) ([#149](https://www.github.com/asbjorjo/VeloTimer/issues/149)) ([f2198e3](https://www.github.com/asbjorjo/VeloTimer/commit/f2198e3d46069a6fdb4ed75a18d23865071f924e))
* **messagebus:** deploy Service Bus topology via Helm pre-install/upgrade hook ([#121](https://www.github.com/asbjorjo/VeloTimer/issues/121)) ([f8538e1](https://www.github.com/asbjorjo/VeloTimer/commit/f8538e1609390c3f1a4880a50113a039c10a9337))
* **notifications:** add bell and banner with cookie hides and prerender ([#190](https://www.github.com/asbjorjo/VeloTimer/issues/190)) ([e587c6e](https://www.github.com/asbjorjo/VeloTimer/commit/e587c6e9f96c68f56dc128cb9f069c166eab1528))
* **notifications:** add realtime snackbars and scoped dismissals ([#124](https://www.github.com/asbjorjo/VeloTimer/issues/124)) ([25bcd57](https://www.github.com/asbjorjo/VeloTimer/commit/25bcd5749236320aa668e0c95db79042fd317e05))
* **notifications:** hide notices automatically once seen ([#299](https://www.github.com/asbjorjo/VeloTimer/issues/299)) ([3588c3e](https://www.github.com/asbjorjo/VeloTimer/commit/3588c3e5320c58076a78824bf6c1b9e68e0739b8))
* **notifications:** pick notice recipients and roles instead of typing raw values ([#247](https://www.github.com/asbjorjo/VeloTimer/issues/247)) ([4f65596](https://www.github.com/asbjorjo/VeloTimer/commit/4f65596ee29aa5342e81001d0448b811b924117b))
* **passing-migration:** add the plan ([f8c4b77](https://www.github.com/asbjorjo/VeloTimer/commit/f8c4b77925053b2844a97cfafa29dee778c38354))
* **preferences:** add user units and time display settings ([#112](https://www.github.com/asbjorjo/VeloTimer/issues/112)) ([a08ed9e](https://www.github.com/asbjorjo/VeloTimer/commit/a08ed9e8dee1cc1335b4fc04f083131e541184a6))
* **profiles:** let users choose a 12- or 24-hour clock ([#235](https://www.github.com/asbjorjo/VeloTimer/issues/235)) ([34695ec](https://www.github.com/asbjorjo/VeloTimer/commit/34695ece29d5ae1ab5f8bc350589d49deb7b2daf))
* **profiles:** let users choose a numeric date format ([#238](https://www.github.com/asbjorjo/VeloTimer/issues/238)) ([de33e14](https://www.github.com/asbjorjo/VeloTimer/commit/de33e1417016fe2b3818cd4b3ecdddea6493cff4))
* **profiles:** save the theme mode to the signed-in account ([#225](https://www.github.com/asbjorjo/VeloTimer/issues/225)) ([ef6a8af](https://www.github.com/asbjorjo/VeloTimer/commit/ef6a8af23c1c4c1d58ce4c6d5fcc63b7a21a8488))
* **statistics:** add admin controls for invalid statistics entries ([#126](https://www.github.com/asbjorjo/VeloTimer/issues/126)) ([7914aac](https://www.github.com/asbjorjo/VeloTimer/commit/7914aac5ee2175d758d03571dfa17e27619dce09))
* **statistics:** add admin database storage page ([#290](https://www.github.com/asbjorjo/VeloTimer/issues/290)) ([9b21f19](https://www.github.com/asbjorjo/VeloTimer/commit/9b21f195e0462d6b4a0ae77882660e3bf1e14895))
* **statistics:** add basic tabbed hall of fame ([#122](https://www.github.com/asbjorjo/VeloTimer/issues/122)) ([77dfa70](https://www.github.com/asbjorjo/VeloTimer/commit/77dfa700161cf2d908c7a25bcffad14c1478aec0))
* **statistics:** add public filtered statistics views ([#111](https://www.github.com/asbjorjo/VeloTimer/issues/111)) ([60add28](https://www.github.com/asbjorjo/VeloTimer/commit/60add2823e1a7b1246e6ba9ba14d4f142cb4f7b8))
* **statistics:** add rider session owner, moving time and session API ([#176](https://www.github.com/asbjorjo/VeloTimer/issues/176)) ([9612470](https://www.github.com/asbjorjo/VeloTimer/commit/96124709510c5a00567f3126c189c5594c90b860))
* **statistics:** add statistics approval thresholds and historical revalidation ([#118](https://www.github.com/asbjorjo/VeloTimer/issues/118)) ([8b55110](https://www.github.com/asbjorjo/VeloTimer/commit/8b551103f5957a239c4194763f01ec93fc602eeb))
* **statistics:** coach live streams and Squad live page ([#256](https://www.github.com/asbjorjo/VeloTimer/issues/256)) ([cb831b0](https://www.github.com/asbjorjo/VeloTimer/commit/cb831b0edea16e78837c63e54ce38c7f2c6049e1))
* **statistics:** dated installation assignments and config versions (replay-safe Phase 4) ([#150](https://www.github.com/asbjorjo/VeloTimer/issues/150)) ([a4bcafc](https://www.github.com/asbjorjo/VeloTimer/commit/a4bcafc0944e184431c52689dedc94e177741174))
* **statistics:** filter and sort admin entries from table headers ([#127](https://www.github.com/asbjorjo/VeloTimer/issues/127)) ([91e5417](https://www.github.com/asbjorjo/VeloTimer/commit/91e5417d270911db50b3b163bf069c4cce4f473f))
* **statistics:** hide facilities without Website (facility subscriptions phase 2) ([#272](https://www.github.com/asbjorjo/VeloTimer/issues/272)) ([9449032](https://www.github.com/asbjorjo/VeloTimer/commit/9449032becdee7c9b0184e525729da4cd633454e))
* **statistics:** keep only each session's best long Multi window ([#293](https://www.github.com/asbjorjo/VeloTimer/issues/293)) ([815a25c](https://www.github.com/asbjorjo/VeloTimer/commit/815a25cb5e1652d2e9f6e62dff5f6a1fdf735055))
* **statistics:** live rider lap times plan and phase 1 stream ([#252](https://www.github.com/asbjorjo/VeloTimer/issues/252)) ([46bb99c](https://www.github.com/asbjorjo/VeloTimer/commit/46bb99c337169388a834bdabf3e2e219d827cd82))
* **statistics:** persist riding sessions in the recompute ([#175](https://www.github.com/asbjorjo/VeloTimer/issues/175)) ([6cc842f](https://www.github.com/asbjorjo/VeloTimer/commit/6cc842f5ca760fbee043a9ecbf8a1ed97db16fcd))
* **statistics:** preload hall of fame categories ([#131](https://www.github.com/asbjorjo/VeloTimer/issues/131)) ([327237b](https://www.github.com/asbjorjo/VeloTimer/commit/327237ba33e12b126213a33d31bd89cfff702ecb))
* **statistics:** raise the riding session gap to one hour ([#295](https://www.github.com/asbjorjo/VeloTimer/issues/295)) ([aadb77c](https://www.github.com/asbjorjo/VeloTimer/commit/aadb77c613c30f42dedba9d68f486a48411ec332))
* **statistics:** recompute operations, backlog metrics and DLQ alerts (replay-safe Phase 5) ([#152](https://www.github.com/asbjorjo/VeloTimer/issues/152)) ([49af510](https://www.github.com/asbjorjo/VeloTimer/commit/49af5108c581818d988336655409656930a4afde))
* **statistics:** recompute samples and entries from passing facts (replay-safe Phase 2) ([#142](https://www.github.com/asbjorjo/VeloTimer/issues/142)) ([32445e9](https://www.github.com/asbjorjo/VeloTimer/commit/32445e9b27998a0bbde781f36663b9135afda8ea))
* **statistics:** reconcile profiles on ownership changes ([5043e48](https://www.github.com/asbjorjo/VeloTimer/commit/5043e48a6ba3c002bafbdd124216fba1dbbed672))
* **statistics:** serve Swagger UI on the dev cluster ([#262](https://www.github.com/asbjorjo/VeloTimer/issues/262)) ([6520582](https://www.github.com/asbjorjo/VeloTimer/commit/6520582a16ff01cea117f86082f90c3bef99166f))
* **statistics:** show entry contributions inline ([#128](https://www.github.com/asbjorjo/VeloTimer/issues/128)) ([cf75969](https://www.github.com/asbjorjo/VeloTimer/commit/cf75969b0ffd786e34a902d838af2bc57e4660d6))
* **statistics:** show results for all configurations of an item ([#316](https://www.github.com/asbjorjo/VeloTimer/issues/316)) ([5453b76](https://www.github.com/asbjorjo/VeloTimer/commit/5453b76583fa1c24f158d948a6dd7f28386d7842))
* **statistics:** show riders their personal bests, lap count and top 10 ([#300](https://www.github.com/asbjorjo/VeloTimer/issues/300)) ([4987c2a](https://www.github.com/asbjorjo/VeloTimer/commit/4987c2a0514a8fa7c75f465fd123baa578ab24a1))
* **statistics:** store integer keys for item, config, version and facility ([#298](https://www.github.com/asbjorjo/VeloTimer/issues/298)) ([56871eb](https://www.github.com/asbjorjo/VeloTimer/commit/56871eb174c4f5c08115eaa119052bdc2cf19d0f))
* **statistics:** support facility-specific lap distances ([#130](https://www.github.com/asbjorjo/VeloTimer/issues/130)) ([a0a56d5](https://www.github.com/asbjorjo/VeloTimer/commit/a0a56d52e7bc7e11cb93f7d43e1ef6b3788f5b27))
* **statistics:** third-party access to live lap times ([#257](https://www.github.com/asbjorjo/VeloTimer/issues/257)) ([1b93100](https://www.github.com/asbjorjo/VeloTimer/commit/1b9310001c2ee0a4fe5cd2e1ce666a646879dc65))
* **timing:** accept messages from enrolled agents only (agent onboarding phase 5) ([#313](https://www.github.com/asbjorjo/VeloTimer/issues/313)) ([8037e11](https://www.github.com/asbjorjo/VeloTimer/commit/8037e11e2d62d1a9f708d119c14bd36f6321b51e))
* **timing:** add admin loop health API, client and BFF routes ([#166](https://www.github.com/asbjorjo/VeloTimer/issues/166)) ([cc6e851](https://www.github.com/asbjorjo/VeloTimer/commit/cc6e8516582ec7c0f85db253660e8c4dafeb8d18))
* **timing:** add loop health gauges and runbook ([#165](https://www.github.com/asbjorjo/VeloTimer/issues/165)) ([d311147](https://www.github.com/asbjorjo/VeloTimer/commit/d3111473b853ebc653b6d0ffa3ea2e3011dcdbdb))
* **timing:** emit ownership changes through transactional outbox ([bbd48c8](https://www.github.com/asbjorjo/VeloTimer/commit/bbd48c8736f70073848e838faba3a9708f694d7f))
* **timing:** enroll agents and issue scoped Service Bus tokens (agent onboarding phase 2) ([#310](https://www.github.com/asbjorjo/VeloTimer/issues/310)) ([30e990e](https://www.github.com/asbjorjo/VeloTimer/commit/30e990e20868285e76e2c2519271b381510192ba))
* **timing:** expose transponder last-seen timestamps ([b20e9c1](https://www.github.com/asbjorjo/VeloTimer/commit/b20e9c1c6a298e2b9aa1c8de60e3167a2ddc524e))
* **timing:** paginate transponder management server-side ([ee1e721](https://www.github.com/asbjorjo/VeloTimer/commit/ee1e72127e9c2d0a9ec967a475a2e92aab4dd985))
* **timing:** reconcile per-agent control subscriptions (agent onboarding phase 3) ([#311](https://www.github.com/asbjorjo/VeloTimer/issues/311)) ([84c4259](https://www.github.com/asbjorjo/VeloTimer/commit/84c4259725fe4ec04fc3dad992eddb3a54122d1c))
* **timing:** record passings as idempotent facts with an outbox event (replay-safe Phase 1) ([#138](https://www.github.com/asbjorjo/VeloTimer/issues/138)) ([a234f13](https://www.github.com/asbjorjo/VeloTimer/commit/a234f13c90d73c77d6710631cf38944885114a4e))
* **timing:** register agents and gate agent messages (agent onboarding phase 1) ([#309](https://www.github.com/asbjorjo/VeloTimer/issues/309)) ([ef11878](https://www.github.com/asbjorjo/VeloTimer/commit/ef118785e7c76c2f96c2e1bd65d4f005d7c497a8))
* **timing:** route passing replays through a session-free replay lane ([#305](https://www.github.com/asbjorjo/VeloTimer/issues/305)) ([02f8a95](https://www.github.com/asbjorjo/VeloTimer/commit/02f8a95976dd6fdb0c53cc9eee7965b75dccd3b5))
* **timing:** store loop status history and passing signal values ([#164](https://www.github.com/asbjorjo/VeloTimer/issues/164)) ([773b5da](https://www.github.com/asbjorjo/VeloTimer/commit/773b5da0bbbf2f2ddbd8033d4b6c0d6c79485d94))
* **transponders:** add column filtering and sorting ([03eb8df](https://www.github.com/asbjorjo/VeloTimer/commit/03eb8dfe5ac858df014e3897a2759e772a169308))
* **transponders:** add ownership-scoped status pages ([74b2cb8](https://www.github.com/asbjorjo/VeloTimer/commit/74b2cb80e1be135fa68a6db8ddd19674a51e60cc))
* **transponders:** use server-side MudDataGrid ([1ea4a81](https://www.github.com/asbjorjo/VeloTimer/commit/1ea4a813cab24872ed4b3c7380f429d66da00321))
* **web:** show transponder last seen in administration ([303e73f](https://www.github.com/asbjorjo/VeloTimer/commit/303e73fa52bb7bfe6df9efadc883538f9aaba3ae))
* **webui:** add a user-facing What's new list to About VeloTime ([#242](https://www.github.com/asbjorjo/VeloTimer/issues/242)) ([bbb989f](https://www.github.com/asbjorjo/VeloTimer/commit/bbb989f63500fdcd80a1e57d038f3175fc1a9709))
* **webui:** add admin loop health pages with charts ([#167](https://www.github.com/asbjorjo/VeloTimer/issues/167)) ([5971853](https://www.github.com/asbjorjo/VeloTimer/commit/5971853c168d11abdbeca04e1ba3fcd55bdf1902))
* **webui:** add cookie consent policy, Privacy page and a disabled consent banner ([#197](https://www.github.com/asbjorjo/VeloTimer/issues/197)) ([a914794](https://www.github.com/asbjorjo/VeloTimer/commit/a914794ec27a3f32ebe2b3efd14aa4df89299ef3))
* **webui:** add rider session pages on the shared components ([#185](https://www.github.com/asbjorjo/VeloTimer/issues/185)) ([ed20739](https://www.github.com/asbjorjo/VeloTimer/commit/ed20739af9a5caac7bd888e9f25d48980bd6c4a0))
* **webui:** basic info screens without JavaScript at /display/{slug}/basic ([#215](https://www.github.com/asbjorjo/VeloTimer/issues/215)) ([bc886b3](https://www.github.com/asbjorjo/VeloTimer/commit/bc886b3e4739d6ef144bfe3d455ff01e9087fdaa))
* **webui:** download riding sessions as FIT and TCX files ([#240](https://www.github.com/asbjorjo/VeloTimer/issues/240)) ([4e4081e](https://www.github.com/asbjorjo/VeloTimer/commit/4e4081e0a85097e8e5a903bbd80f1e08ba534cdb))
* **webui:** expandable session sets with their chart and results ([#250](https://www.github.com/asbjorjo/VeloTimer/issues/250)) ([b57f685](https://www.github.com/asbjorjo/VeloTimer/commit/b57f685e3a96d9308f110d0a0e4eaf637c8c76c9))
* **webui:** improve app bar profile and language controls ([4a183b8](https://www.github.com/asbjorjo/VeloTimer/commit/4a183b82cb5d81db8ff3a7bc6be30e7f52dde17f))
* **webui:** list statistics items lap first, then by increasing distance ([#202](https://www.github.com/asbjorjo/VeloTimer/issues/202)) ([13255c0](https://www.github.com/asbjorjo/VeloTimer/commit/13255c069fe4d9cf8d65111828f083be6378e1d9))
* **webui:** live page with lap times and spoken pacing callouts ([#255](https://www.github.com/asbjorjo/VeloTimer/issues/255)) ([a82aa71](https://www.github.com/asbjorjo/VeloTimer/commit/a82aa714442c5e1895e76eabf6b4dd055c2cde02))
* **webui:** localize data grid pager ([6f832a5](https://www.github.com/asbjorjo/VeloTimer/commit/6f832a51b37b610f3e89c3e4d7827d8f6d7f9903))
* **webui:** move auth actions to top bar ([832bd1f](https://www.github.com/asbjorjo/VeloTimer/commit/832bd1f4ec757f44decee3266cd6a1e55bf4c54f))
* **webui:** move linked accounts to the Account Security tab ([#285](https://www.github.com/asbjorjo/VeloTimer/issues/285)) ([5de1bc3](https://www.github.com/asbjorjo/VeloTimer/commit/5de1bc30ea5f53fdeb7c9aac112693b9fb27d059))
* **webui:** rank today's riders by lap count or distance on Today ([#244](https://www.github.com/asbjorjo/VeloTimer/issues/244)) ([b3d791e](https://www.github.com/asbjorjo/VeloTimer/commit/b3d791e6cb930460d5de4aead4bd6b22c58861b6))
* **webui:** rebuild the notification admin editor ([#192](https://www.github.com/asbjorjo/VeloTimer/issues/192)) ([3998e2a](https://www.github.com/asbjorjo/VeloTimer/commit/3998e2abf1fb305b3bf6f6ea8dac01f81d4e4ff2))
* **webui:** redesign phase 4, rider area and home facility ([#189](https://www.github.com/asbjorjo/VeloTimer/issues/189)) ([470f069](https://www.github.com/asbjorjo/VeloTimer/commit/470f0699857d52be9a11b0d6bf7981efe058c02b))
* **webui:** redesign phase 5, admin area ([#191](https://www.github.com/asbjorjo/VeloTimer/issues/191)) ([307265a](https://www.github.com/asbjorjo/VeloTimer/commit/307265a21cc145c286e30a84398d0767b51bad58))
* **webui:** replace IDs in the admin UI with name pickers and labels ([#174](https://www.github.com/asbjorjo/VeloTimer/issues/174)) ([33f7eaf](https://www.github.com/asbjorjo/VeloTimer/commit/33f7eaf26a6955015f474ea4f44dbc43c452b65d))
* **webui:** restyle the language selector as an app bar pill menu ([#203](https://www.github.com/asbjorjo/VeloTimer/issues/203)) ([2023e15](https://www.github.com/asbjorjo/VeloTimer/commit/2023e15bf51fdff0440b9c6d291a7c81d0587bf6))
* **webui:** shared page, table and state components (redesign phase 2) ([#183](https://www.github.com/asbjorjo/VeloTimer/issues/183)) ([a6f6bef](https://www.github.com/asbjorjo/VeloTimer/commit/a6f6bef1117f14fcffa081d8d1f0db3cdb746eef))
* **webui:** show application version on about page ([2ec17f8](https://www.github.com/asbjorjo/VeloTimer/commit/2ec17f8cd33de642edc738b54a01cb254f31208b))
* **webui:** show distances over 10 km in kilometres ([#274](https://www.github.com/asbjorjo/VeloTimer/issues/274)) ([bacb17d](https://www.github.com/asbjorjo/VeloTimer/commit/bacb17d9dae06f655ea0002dca78e1b1d9fdd9fe))
* **webui:** show distances over 100 km without decimals ([#280](https://www.github.com/asbjorjo/VeloTimer/issues/280)) ([16277d3](https://www.github.com/asbjorjo/VeloTimer/commit/16277d39865df2a9aa0d14a62301bba5d5816924))
* **webui:** show today's most laps as a tile in Today's best ([#245](https://www.github.com/asbjorjo/VeloTimer/issues/245)) ([cd1b0f1](https://www.github.com/asbjorjo/VeloTimer/commit/cd1b0f1f4a768685a48af2db83e97b6745f4aa49))
* **webui:** show yesterday on Today until today has activity ([#259](https://www.github.com/asbjorjo/VeloTimer/issues/259)) ([5846c39](https://www.github.com/asbjorjo/VeloTimer/commit/5846c3938ac5e8a9edd7bd05db3277cbc9470a52))
* **webui:** statistics configuration history and backdated edits ([#322](https://www.github.com/asbjorjo/VeloTimer/issues/322)) ([04c26b2](https://www.github.com/asbjorjo/VeloTimer/commit/04c26b2e7a00ae7b78f4b0a195ca7f306164ddd5))
* **webui:** Today home, All results and Hall of Fame podium (redesign phase 3) ([#186](https://www.github.com/asbjorjo/VeloTimer/issues/186)) ([fe1b5cd](https://www.github.com/asbjorjo/VeloTimer/commit/fe1b5cda7a3bb767fe6aa5348cbd61e03b0261ae))
* **webui:** track-lines theme and three-area app shell (redesign phase 1) ([#181](https://www.github.com/asbjorjo/VeloTimer/issues/181)) ([b301270](https://www.github.com/asbjorjo/VeloTimer/commit/b30127056f50d1809090ba2764187cec520bb05e))

### Bug Fixes

* Add azure messaging traces ([7ee0d16](https://www.github.com/asbjorjo/VeloTimer/commit/7ee0d1655ed96747cac6a8f7ae3e8512dd1f199c))
* Add DNS SRV service discovery ([1f86abe](https://www.github.com/asbjorjo/VeloTimer/commit/1f86abef685f5c8e68a4d7040d70ee0e7c56a822))
* Add explicit filter for otel loggin ([81ab2c4](https://www.github.com/asbjorjo/VeloTimer/commit/81ab2c482732de1a2f6b398742da8eef68499b33))
* Add forwarded headers from gateway ([bca0b8c](https://www.github.com/asbjorjo/VeloTimer/commit/bca0b8c6e6a3a5efe0578eda76cc11312e139485))
* Add generated API spec ([118e869](https://www.github.com/asbjorjo/VeloTimer/commit/118e8698fc3a671d6e1b2dc75c8f7f054a6e1a23))
* Add keycloak reference to services in apphost ([b5290e9](https://www.github.com/asbjorjo/VeloTimer/commit/b5290e94ad76153d6d77ce53820eca1557d92b96))
* Add logging to otlp ([c5dd92d](https://www.github.com/asbjorjo/VeloTimer/commit/c5dd92da5a67773cec861034ecc5452a78c7118d))
* Add package repository ([4f8a17f](https://www.github.com/asbjorjo/VeloTimer/commit/4f8a17fe30361335c1681640045f8162615ba860))
* Add subscription filters ([717d554](https://www.github.com/asbjorjo/VeloTimer/commit/717d554ba623fdbfb1477d38c20d9892e1cce214))
* Add suffic for dns srv service discovery ([ff15a1b](https://www.github.com/asbjorjo/VeloTimer/commit/ff15a1b147f1b4f6620b318def28259653068679))
* Add version to project ([fef4eab](https://www.github.com/asbjorjo/VeloTimer/commit/fef4eab2902c0337cc23f43d1bebfa0a1f086eef))
* Align package versions ([10d9694](https://www.github.com/asbjorjo/VeloTimer/commit/10d969425c845f4eaf04501982123edb2876a367))
* Align versions ([bec037f](https://www.github.com/asbjorjo/VeloTimer/commit/bec037f08f61d36179f77aa3f343d2ea7a5f8271))
* Apply https to development ([4c01816](https://www.github.com/asbjorjo/VeloTimer/commit/4c01816a3d06fd966bb2d089130c08f3ff12f542))
* Bump version ([dde23fb](https://www.github.com/asbjorjo/VeloTimer/commit/dde23fb9cb172ed264f11c8c30f46869147e08c4))
* Conflict ([98c3834](https://www.github.com/asbjorjo/VeloTimer/commit/98c383488aee3c230ac74352ffa73874729fe87c))
* Conflict ([f953577](https://www.github.com/asbjorjo/VeloTimer/commit/f95357761015e9dde5f8d636eef6cff77e9bba1b))
* Container image and do not build test as container ([c5b86a8](https://www.github.com/asbjorjo/VeloTimer/commit/c5b86a8a1b0c3a86f6c1ec48cabaf373c95fbe84))
* Correct URL for login/out ([e6ca92e](https://www.github.com/asbjorjo/VeloTimer/commit/e6ca92efb197962bb0456fdeb3beae8b74822b8e))
* Desperate times ([786b688](https://www.github.com/asbjorjo/VeloTimer/commit/786b6882ef8a2ccffe8365ad0b4e8c0972d4ba3e))
* Do not call addopentelemetry to register meters and sources ([c1f82d0](https://www.github.com/asbjorjo/VeloTimer/commit/c1f82d0d168bb69e56a28e7bec2b3c5de379f57e))
* Do not include API assets in client ([9239a0f](https://www.github.com/asbjorjo/VeloTimer/commit/9239a0f27f2e67717af72c50beea09099222e142))
* Do not publish test projects ([3590a95](https://www.github.com/asbjorjo/VeloTimer/commit/3590a95f9c9ae3c5caf52b7432cecf16bb75d350))
* Do not use --include-symbols ([3450426](https://www.github.com/asbjorjo/VeloTimer/commit/3450426463e3b6aaf95bac5f2b922a1f486b7475))
* Drop ContainerRegistry from publish command ([e2c55f9](https://www.github.com/asbjorjo/VeloTimer/commit/e2c55f94ad21df4d8e1c96e65faeeaaebb37b138))
* Enable all sorts of endpoint resulotion ([cbd4e72](https://www.github.com/asbjorjo/VeloTimer/commit/cbd4e72dc422836afcb19346703822efd173994d))
* Enable provisioning for agent ([64f5fcf](https://www.github.com/asbjorjo/VeloTimer/commit/64f5fcfa8a4418757db4e80e2bf784950a89a07a))
* Enable topology provisioning for all modules ([d89f741](https://www.github.com/asbjorjo/VeloTimer/commit/d89f7412bb13a7d8ab9245d8d33b49e1e1a98de2))
* Force build ([2724ff7](https://www.github.com/asbjorjo/VeloTimer/commit/2724ff711d251cfd475dde4d0f3419ea787e918c))
* Force build ([017efe6](https://www.github.com/asbjorjo/VeloTimer/commit/017efe6f6b72485b98ce47b1d2917f24c76623be))
* force rebuild ([9d032f1](https://www.github.com/asbjorjo/VeloTimer/commit/9d032f1ad1a48e31308464ae8f538a4244cc305c))
* Interceptor can go when instrumenting servicebus ([23e86d5](https://www.github.com/asbjorjo/VeloTimer/commit/23e86d5343cc234ce939d05aecbd0179c8d6e87f))
* Just force scheme to https ([d2b044b](https://www.github.com/asbjorjo/VeloTimer/commit/d2b044b2f1571d37b8bff0ae67588f09f5f6ab67))
* Just go back to defaults ([8d61cb7](https://www.github.com/asbjorjo/VeloTimer/commit/8d61cb7c1a6ad9aca8d87e923c95f48fda7c5006))
* Just use OpenAPI project reference.... ([b6e6189](https://www.github.com/asbjorjo/VeloTimer/commit/b6e6189bb82f7fb951fc716afcd8591c93cc31cf))
* Mockup some UI things ([c21346c](https://www.github.com/asbjorjo/VeloTimer/commit/c21346ca14981c9ae2e11a81f7fc4892469e9857))
* Move migration history to ef schema ([db3e856](https://www.github.com/asbjorjo/VeloTimer/commit/db3e856ba87f90c1d018e1639aad6911aca19141))
* Prefix service name with velotime ([82f87b9](https://www.github.com/asbjorjo/VeloTimer/commit/82f87b918ee44f8b82f96318c164affd7ceddbbd))
* Re-run migrations ([9ec6bf7](https://www.github.com/asbjorjo/VeloTimer/commit/9ec6bf74298e1c042bf62555b00ed15e64233f28))
* Remove -test suffix from messaging topics ([f07379e](https://www.github.com/asbjorjo/VeloTimer/commit/f07379e0d41cb63a6afc2098d87db9a2f880f4fb))
* Remove adding otel exporter to logging ([3536d3b](https://www.github.com/asbjorjo/VeloTimer/commit/3536d3b23cd30d3e78c843fa45ce131f304664da))
* Remove DNS SRV service discovery ([a5788ff](https://www.github.com/asbjorjo/VeloTimer/commit/a5788ff47003cd18324c48942e34eb40553192e9))
* Remove explicit filter for otel logs ([26955df](https://www.github.com/asbjorjo/VeloTimer/commit/26955dfe23d5bb87b6d412faed31ae55018486f5))
* Remove unused import ([ed273af](https://www.github.com/asbjorjo/VeloTimer/commit/ed273aff6e4ee6cc3d8cda8797bb957805998b48))
* Required for something ([7c0812d](https://www.github.com/asbjorjo/VeloTimer/commit/7c0812dc43da5a6bbaceb63c8d9f145409fca37c))
* Required for something ([d2ccb94](https://www.github.com/asbjorjo/VeloTimer/commit/d2ccb94b375db59b9ef40d1128b9f3512aed8fd3))
* reset agent version ([c3b7938](https://www.github.com/asbjorjo/VeloTimer/commit/c3b7938b2e613c53effc4d080bc8c3604fc4237e))
* See if publish runs ([5fb53e4](https://www.github.com/asbjorjo/VeloTimer/commit/5fb53e4369ce331a999d5931580d20e677a616f1))
* Send token with API requests ([a832b05](https://www.github.com/asbjorjo/VeloTimer/commit/a832b0557c339cd8416c731d33932656b758d383))
* Set authority explicitly outside development ([7e2acfc](https://www.github.com/asbjorjo/VeloTimer/commit/7e2acfc01a3714c2fd63f4867977a5aaa833f328))
* Set container image names ([88b9803](https://www.github.com/asbjorjo/VeloTimer/commit/88b9803c570167f8b75f6ff9d47e9675f5f29988))
* Switch all to aspnet base image ([cf9b6da](https://www.github.com/asbjorjo/VeloTimer/commit/cf9b6da3b7f573965c113327ea4babc9ed198f83))
* Tag all images with version ([b223691](https://www.github.com/asbjorjo/VeloTimer/commit/b22369105bd1fbb1d9f2e6bd23d70042326b1492))
* Token endpoint ([510aa67](https://www.github.com/asbjorjo/VeloTimer/commit/510aa67bae7158e0b013e0037df88aa8e4460b7b))
* Try explicit config of log export ([369bd1d](https://www.github.com/asbjorjo/VeloTimer/commit/369bd1d99de22dd8725b19bc125c5335db5d7993))
* Try to change order of otel registrations ([0ca8c25](https://www.github.com/asbjorjo/VeloTimer/commit/0ca8c253367af2941f4e6bec07bb827660f708b8))
* Update container base image to use alpine variant ([22d19cb](https://www.github.com/asbjorjo/VeloTimer/commit/22d19cbf98722e26e7cc567fcacf1fe08392856d))
* Update container base image to use alpine variant ([e37d678](https://www.github.com/asbjorjo/VeloTimer/commit/e37d6784c709d55d8e31194eb72157ab42e1378b))
* Update project file for container configuration ([9589900](https://www.github.com/asbjorjo/VeloTimer/commit/9589900a276a9929d7736d6e6de2527cb9f270c6))
* Update project file for container settings and globalization ([ba2c5a4](https://www.github.com/asbjorjo/VeloTimer/commit/ba2c5a4569913873467a324062e2acef706a7b9a))
* Use correct method to get facility ([a83e22d](https://www.github.com/asbjorjo/VeloTimer/commit/a83e22d4bc719a0a2e733581fa69d8e5c3ce6452))
* Use duende things, not keycloak ([6e4aef7](https://www.github.com/asbjorjo/VeloTimer/commit/6e4aef781533e0eba7c3fc4103671dcc12fc3075))
* Use http for internal services ([fe1854c](https://www.github.com/asbjorjo/VeloTimer/commit/fe1854cd62acc338daf69faefb5d3a4721ed60ef))
* Use snake case at runtime ([a15c2d1](https://www.github.com/asbjorjo/VeloTimer/commit/a15c2d1413b1f2a2ff063de53d1b64622c7ef7c8))
* Where to push images ([2701ebe](https://www.github.com/asbjorjo/VeloTimer/commit/2701ebe24c94b297451e9bbd5e478d30b44bcb65))
* Wrong case in filename ([06cccf3](https://www.github.com/asbjorjo/VeloTimer/commit/06cccf33539b110350b3ab6697c3ca9315936ed6))
* **access:** read the user directory with the frontend service account ([#234](https://www.github.com/asbjorjo/VeloTimer/issues/234)) ([d4dd9b4](https://www.github.com/asbjorjo/VeloTimer/commit/d4dd9b4ddd856226c0ea2819cb2c8d1828709557))
* **agent:** make agent messaging resilient to Service Bus outages ([#116](https://www.github.com/asbjorjo/VeloTimer/issues/116)) ([5cc9b00](https://www.github.com/asbjorjo/VeloTimer/commit/5cc9b000c844b7383a6fcbfadc92ae19d8cc56eb))
* **agent:** reference EF Core directly so agents ship the version they compile against ([#198](https://www.github.com/asbjorjo/VeloTimer/issues/198)) ([50b1400](https://www.github.com/asbjorjo/VeloTimer/commit/50b14002518201f4a268a85d0b97c8c908a95892))
* **agent:** use the aspnet base image for agent containers ([#196](https://www.github.com/asbjorjo/VeloTimer/issues/196)) ([c787221](https://www.github.com/asbjorjo/VeloTimer/commit/c7872217321c6a81d89c0d4bc0394b6fe160fd31))
* **build:** align Ui.Tokens version with the other projects ([#228](https://www.github.com/asbjorjo/VeloTimer/issues/228)) ([0b97aff](https://www.github.com/asbjorjo/VeloTimer/commit/0b97aff8140ebd803b4bf9f5b4ef78d3f5a40d1d))
* **cache:** merge backend cache corrections into v2 ([3939625](https://www.github.com/asbjorjo/VeloTimer/commit/393962576c560d365b80af9986ca7beba7c710d4))
* **cache:** unify backend invalidation and correct cache behavior ([1e83754](https://www.github.com/asbjorjo/VeloTimer/commit/1e83754f2188c62a2507c06c27725156b0d4bb89))
* **chart:** add facilities API service mapping to stats ([2c43b90](https://www.github.com/asbjorjo/VeloTimer/commit/2c43b90e204b7f27877214aaebd43f4890f7014f))
* **charts:** give module APIs http endpoints for reference checks ([#200](https://www.github.com/asbjorjo/VeloTimer/issues/200)) ([d677696](https://www.github.com/asbjorjo/VeloTimer/commit/d677696ed403c909de5bf35a3bc8311b1ce04952))
* **charts:** run bootstrap as a hook after schema migrations ([#232](https://www.github.com/asbjorjo/VeloTimer/issues/232)) ([d7ce8d9](https://www.github.com/asbjorjo/VeloTimer/commit/d7ce8d95bd3b8f5c449d36240a3540a6749c1d88))
* **ci:** pass repository secrets to the development publish workflow ([#271](https://www.github.com/asbjorjo/VeloTimer/issues/271)) ([fe8e68d](https://www.github.com/asbjorjo/VeloTimer/commit/fe8e68d9811fc3f5648c2d71d73ed8a8da376c5a))
* **ci:** rank a release above its prereleases in the version check ([#334](https://www.github.com/asbjorjo/VeloTimer/issues/334)) ([0de1251](https://www.github.com/asbjorjo/VeloTimer/commit/0de125111b852e1c93f3e490d3f9e3482afa65e5))
* **ci:** repair Charts CI and Development Release on v2 ([#134](https://www.github.com/asbjorjo/VeloTimer/issues/134)) ([4efebce](https://www.github.com/asbjorjo/VeloTimer/commit/4efebcefe919877633c293351de56ef7f7ccc4e1))
* **displays:** align displays project versions with the release ([#212](https://www.github.com/asbjorjo/VeloTimer/issues/212)) ([61f7116](https://www.github.com/asbjorjo/VeloTimer/commit/61f7116f2d5a3386f7444e19a116f0cd2e13c4b9))
* **displays:** use the shared distance rule and full-width headings on info screens ([#319](https://www.github.com/asbjorjo/VeloTimer/issues/319)) ([e57bf8c](https://www.github.com/asbjorjo/VeloTimer/commit/e57bf8ca107e93694594aa4a9a406bf802405f8c))
* **facilities:** start immediate timing links on the whole minute ([#204](https://www.github.com/asbjorjo/VeloTimer/issues/204)) ([63f5f99](https://www.github.com/asbjorjo/VeloTimer/commit/63f5f999cdba0e5fd1cf1e751038e903fc8195ea))
* **messaging:** batch outbox sends, add outbox backlog metrics, hold more rider sessions ([#287](https://www.github.com/asbjorjo/VeloTimer/issues/287)) ([66456e7](https://www.github.com/asbjorjo/VeloTimer/commit/66456e717ed4abdfd5f45e8640592989a2d61e6c))
* **messaging:** purge delivered outbox messages after an hour ([#294](https://www.github.com/asbjorjo/VeloTimer/issues/294)) ([8cfc63d](https://www.github.com/asbjorjo/VeloTimer/commit/8cfc63dda9be2857468db3d71fa9d532fc678ea1))
* **notifications:** import the published browser module from app root ([46e8dc0](https://www.github.com/asbjorjo/VeloTimer/commit/46e8dc07c84f3b359f77c6758b9775fe15f45374))
* **platform:** align the Export library version with the release ([#241](https://www.github.com/asbjorjo/VeloTimer/issues/241)) ([cb85178](https://www.github.com/asbjorjo/VeloTimer/commit/cb8517883309e6f602ebd3a5e624b690884d6d3f))
* **platform:** finish PostgreSQL 18 restrict and microsecond audits ([#275](https://www.github.com/asbjorjo/VeloTimer/issues/275)) ([15900a3](https://www.github.com/asbjorjo/VeloTimer/commit/15900a3ca8c8c188731c97e1b46ace05b7d56c14))
* **platform:** run integration tests in CI and fix what they expose ([#268](https://www.github.com/asbjorjo/VeloTimer/issues/268)) ([4ab63b7](https://www.github.com/asbjorjo/VeloTimer/commit/4ab63b7edccfd7fcae60326449f8b954f443dc4d))
* **statistics:** add required intermediate statistics points ([#125](https://www.github.com/asbjorjo/VeloTimer/issues/125)) ([c0f20a3](https://www.github.com/asbjorjo/VeloTimer/commit/c0f20a3a982cdd53c0f413b1377b2ab2ff8949c6))
* **statistics:** apply undated course point edits to all history ([#188](https://www.github.com/asbjorjo/VeloTimer/issues/188)) ([fd54aa6](https://www.github.com/asbjorjo/VeloTimer/commit/fd54aa69aea7ee1c09cfeefd3a588fc9dbbb02a3))
* **statistics:** cache facility and item keys for public result reads ([#317](https://www.github.com/asbjorjo/VeloTimer/issues/317)) ([6beb740](https://www.github.com/asbjorjo/VeloTimer/commit/6beb7404db155e8b533beaf454af79453e99f0ed))
* **statistics:** fast windowed leaderboards for info screens, stale panels over failures ([#289](https://www.github.com/asbjorjo/VeloTimer/issues/289)) ([444d9ad](https://www.github.com/asbjorjo/VeloTimer/commit/444d9add2684439fa076e4cd9693a1cd0ef8da39))
* **statistics:** get hall of fame using group by ([694c2fc](https://www.github.com/asbjorjo/VeloTimer/commit/694c2fceea0f49cb1cc4687933b874c361d6aec6))
* **statistics:** make the Hall of Fame index migration re-runnable ([#229](https://www.github.com/asbjorjo/VeloTimer/issues/229)) ([fd0c5d1](https://www.github.com/asbjorjo/VeloTimer/commit/fd0c5d1d6d330e4570c6f75592b9e1a7f027714c))
* **statistics:** probe leaderboards per rider and keep only lap counters per hour ([#291](https://www.github.com/asbjorjo/VeloTimer/issues/291)) ([c957307](https://www.github.com/asbjorjo/VeloTimer/commit/c95730717cc1150bd6373f271318e13bcb559f36))
* **statistics:** read all-time lap totals from trigger-kept running totals ([#283](https://www.github.com/asbjorjo/VeloTimer/issues/283)) ([ca86ce1](https://www.github.com/asbjorjo/VeloTimer/commit/ca86ce15c56d50a888f54b3511c51e40dedd0d32))
* **statistics:** read info screen latest results from a (facility, item, time) index ([#314](https://www.github.com/asbjorjo/VeloTimer/issues/314)) ([4b8895d](https://www.github.com/asbjorjo/VeloTimer/commit/4b8895d1cd377d02664c5508cd24596761062999))
* **statistics:** scope course config recomputes to the changed facility ([#223](https://www.github.com/asbjorjo/VeloTimer/issues/223)) ([bed9949](https://www.github.com/asbjorjo/VeloTimer/commit/bed9949d666278c183e52a58b761fa266ccd1cda))
* **statistics:** Simplify HOF query ([0ec2ffe](https://www.github.com/asbjorjo/VeloTimer/commit/0ec2ffecc4efd95f52a47f6d847563adc8e1792e))
* **statistics:** sorting direction for hof query ([1598daa](https://www.github.com/asbjorjo/VeloTimer/commit/1598daab858ebefb836682382233f420cb59c8c6))
* **statistics:** statistics start lookup for multi-segment items ([#123](https://www.github.com/asbjorjo/VeloTimer/issues/123)) ([4eb71c2](https://www.github.com/asbjorjo/VeloTimer/commit/4eb71c21f102080006c3ce2294cd74d1d281890d))
* **statistics:** tolerate a missing time_end index in the Hall of Fame migration ([#227](https://www.github.com/asbjorjo/VeloTimer/issues/227)) ([e97f232](https://www.github.com/asbjorjo/VeloTimer/commit/e97f23218a7efa96cd7e412c03197640f13bad82))
* **statistics:** undo hof query changes ([67318e7](https://www.github.com/asbjorjo/VeloTimer/commit/67318e76591a877782bfd699b9e872591a6a52d7))
* **timing:** resolve transponders by ProChip transponder type ([#146](https://www.github.com/asbjorjo/VeloTimer/issues/146)) ([fd7965a](https://www.github.com/asbjorjo/VeloTimer/commit/fd7965aff6724768976e437f56e830a02c0c3b0f))
* **ui:** remove login item from side menu ([0446357](https://www.github.com/asbjorjo/VeloTimer/commit/0446357777845b41a2a8aa4602149733085ca2de))
* **users-migration:** log and skip riders whose identity lookup fails ([2779a45](https://www.github.com/asbjorjo/VeloTimer/commit/2779a458ee4e5f1cf77532319efb33d23116d281))
* **users-migration:** make ownership and profile migration retry-safe ([2081b32](https://www.github.com/asbjorjo/VeloTimer/commit/2081b3207e9566bef03bb0287f7109ffdf922cbb))
* **users-migration:** normalize rider names before creating Keycloak users ([824130d](https://www.github.com/asbjorjo/VeloTimer/commit/824130d368b13e0f7fbfb6f783b92a17dcd13bd0))
* **webui:** cache preferences and isolate lookup snapshots ([175bf7e](https://www.github.com/asbjorjo/VeloTimer/commit/175bf7e3a3df80d31aadc84717ba496b66dae705))
* **webui:** cache statistics configurations in a serializable snapshot ([#172](https://www.github.com/asbjorjo/VeloTimer/issues/172)) ([8c98d41](https://www.github.com/asbjorjo/VeloTimer/commit/8c98d4180f9f2c256bd2736da0994fb71b4232a6))
* **webui:** deduplicate hall of fame selection requests ([223d936](https://www.github.com/asbjorjo/VeloTimer/commit/223d9368ddc3d3c131c49e938db74505596a8dfc))
* **webui:** derive public statistics selection from the URI ([8aaee9a](https://www.github.com/asbjorjo/VeloTimer/commit/8aaee9ad851b40b7e845d65cc2dee6a8f5cf05e3))
* **webui:** drop the slow last-30-days table from the front page ([#237](https://www.github.com/asbjorjo/VeloTimer/issues/237)) ([6e6c932](https://www.github.com/asbjorjo/VeloTimer/commit/6e6c932b8176de841f030d715ef9abe1a0b30886))
* **webui:** follow selected language for date and time formatting ([#115](https://www.github.com/asbjorjo/VeloTimer/issues/115)) ([d48eafe](https://www.github.com/asbjorjo/VeloTimer/commit/d48eafe2907c77650f3fdd01e342158312738533))
* **webui:** keep results speed and date readable on phones ([#288](https://www.github.com/asbjorjo/VeloTimer/issues/288)) ([b838248](https://www.github.com/asbjorjo/VeloTimer/commit/b838248dc1057b4284565a371b5e4e57cfb7ed27))
* **webui:** keep rider session tables inside the viewport ([#222](https://www.github.com/asbjorjo/VeloTimer/issues/222)) ([9d51e26](https://www.github.com/asbjorjo/VeloTimer/commit/9d51e26e46eb59fba67cc72ef3c9d3b0fd9ea3b3))
* **webui:** keep the timing point editor open across layout re-renders ([#201](https://www.github.com/asbjorjo/VeloTimer/issues/201)) ([445d092](https://www.github.com/asbjorjo/VeloTimer/commit/445d092f996f7211c1ba9b7d1c373313f3e61704))
* **webui:** leave invalid efforts out of the session speed chart ([#236](https://www.github.com/asbjorjo/VeloTimer/issues/236)) ([d053393](https://www.github.com/asbjorjo/VeloTimer/commit/d053393f4c25b6ba51501d32bfe315b1be8ea340))
* **webui:** list unassigned installations in the admin lookup ([#199](https://www.github.com/asbjorjo/VeloTimer/issues/199)) ([e308467](https://www.github.com/asbjorjo/VeloTimer/commit/e3084679e462e79626295a2cc59488ce6fe26fe2))
* **webui:** make Results app bar link navigate and dock admin rail beside content ([#230](https://www.github.com/asbjorjo/VeloTimer/issues/230)) ([7ead815](https://www.github.com/asbjorjo/VeloTimer/commit/7ead81592cbf2955b28813b98cca28adc4176e9a))
* **webui:** make the account menu open and keep the app bar usable on phones ([#211](https://www.github.com/asbjorjo/VeloTimer/issues/211)) ([53996f3](https://www.github.com/asbjorjo/VeloTimer/commit/53996f3a77a178077d77e25b3f6e04dde2dbc663))
* **webui:** merge isolated UI caching into v2 ([b796c42](https://www.github.com/asbjorjo/VeloTimer/commit/b796c423ff8b1d0d14ee3d39551791766695ad50))
* **webui:** merge login issuer correction into v2 ([f613190](https://www.github.com/asbjorjo/VeloTimer/commit/f613190d7574a83e8a5e79b46c463cbda365c58f))
* **webui:** omit null facility from hall of fame URLs ([06b29af](https://www.github.com/asbjorjo/VeloTimer/commit/06b29af4001b9d3359b0ae2e1a3a779a4595d567))
* **webui:** order Today's best results lap first using item distances ([#209](https://www.github.com/asbjorjo/VeloTimer/issues/209)) ([79a5171](https://www.github.com/asbjorjo/VeloTimer/commit/79a5171f916fb46c4c932e2fed5d963579383c58))
* **webui:** place pursuit lines mid-straight in the course layout drawing ([#246](https://www.github.com/asbjorjo/VeloTimer/issues/246)) ([33a94fb](https://www.github.com/asbjorjo/VeloTimer/commit/33a94fb9de069e83f1f62cceef3618e46f563db8))
* **webui:** preserve validated issuer in login tickets ([936b0cb](https://www.github.com/asbjorjo/VeloTimer/commit/936b0cbbdf7724294e661d8cb4e7a78d0578f91f))
* **webui:** reject protocol-relative login return URLs ([#135](https://www.github.com/asbjorjo/VeloTimer/issues/135)) ([556a008](https://www.github.com/asbjorjo/VeloTimer/commit/556a00895c958bc350f913b054a65e4d84c5c331))
* **webui:** show speed as the headline on the Hall of Fame lap podium ([#194](https://www.github.com/asbjorjo/VeloTimer/issues/194)) ([203845f](https://www.github.com/asbjorjo/VeloTimer/commit/203845f23b7723c386e9e9e4e31c6634df361ccd))
* **webui:** show today's fastest lap in the Today hero ([#195](https://www.github.com/asbjorjo/VeloTimer/issues/195)) ([0df4b13](https://www.github.com/asbjorjo/VeloTimer/commit/0df4b13def9c55c6bfd5a6b356cb37a5484d2759))
* **webui:** stop editor drawers getting stuck after clicking outside ([#248](https://www.github.com/asbjorjo/VeloTimer/issues/248)) ([5f9a351](https://www.github.com/asbjorjo/VeloTimer/commit/5f9a351ade8979c1c24f5a7b9a2d90744147c6bc))
* **webui:** strip line breaks from request paths in BFF failure logs ([#325](https://www.github.com/asbjorjo/VeloTimer/issues/325)) ([1de634d](https://www.github.com/asbjorjo/VeloTimer/commit/1de634d528e866fa45b8fe28dd37c52824af0a1a))
* **webui:** visible facilities for signed-out visitors and a disabled label for admins ([#281](https://www.github.com/asbjorjo/VeloTimer/issues/281)) ([96bd667](https://www.github.com/asbjorjo/VeloTimer/commit/96bd667bcba1d59ba960306cc2e2c847e25b43ff))

<a name="2.1.0"></a>
## [2.1.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0) (2026-12-04)

### Features

* **platform:** release VeloTimer v2 ([#324](https://www.github.com/asbjorjo/VeloTimer/issues/324)) ([14dfe12](https://www.github.com/asbjorjo/VeloTimer/commit/14dfe12fbfb359f4be4dcc58bbe95db5e5f13bcf))

<a name="2.1.0-alpha.152"></a>
## [2.1.0-alpha.152](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.152) (2026-12-04)

### Bug Fixes

* **webui:** strip line breaks from request paths in BFF failure logs ([#325](https://www.github.com/asbjorjo/VeloTimer/issues/325)) ([1de634d](https://www.github.com/asbjorjo/VeloTimer/commit/1de634d528e866fa45b8fe28dd37c52824af0a1a))

<a name="2.1.0-alpha.151"></a>
## [2.1.0-alpha.151](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.151) (2026-12-04)

### Features

* **webui:** statistics configuration history and backdated edits ([#322](https://www.github.com/asbjorjo/VeloTimer/issues/322)) ([04c26b2](https://www.github.com/asbjorjo/VeloTimer/commit/04c26b2e7a00ae7b78f4b0a195ca7f306164ddd5))

<a name="2.1.0-alpha.150"></a>
## [2.1.0-alpha.150](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.150) (2026-12-04)

### Features

* **ci:** release stable versions from master ([#320](https://www.github.com/asbjorjo/VeloTimer/issues/320)) ([dc96c1a](https://www.github.com/asbjorjo/VeloTimer/commit/dc96c1a8ecab7810d947b3e9d2adf67834bca789))

<a name="2.1.0-alpha.149"></a>
## [2.1.0-alpha.149](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.149) (2026-12-03)

### Bug Fixes

* **displays:** use the shared distance rule and full-width headings on info screens ([#319](https://www.github.com/asbjorjo/VeloTimer/issues/319)) ([e57bf8c](https://www.github.com/asbjorjo/VeloTimer/commit/e57bf8ca107e93694594aa4a9a406bf802405f8c))

<a name="2.1.0-alpha.148"></a>
## [2.1.0-alpha.148](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.148) (2026-12-03)

### Features

* **displays:** let info screen panels hide their title bar ([#318](https://www.github.com/asbjorjo/VeloTimer/issues/318)) ([c33a0b0](https://www.github.com/asbjorjo/VeloTimer/commit/c33a0b0c4d211e527227a163b9afe5cdf444a474))

<a name="2.1.0-alpha.147"></a>
## [2.1.0-alpha.147](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.147) (2026-12-03)

### Features

* **statistics:** show results for all configurations of an item ([#316](https://www.github.com/asbjorjo/VeloTimer/issues/316)) ([5453b76](https://www.github.com/asbjorjo/VeloTimer/commit/5453b76583fa1c24f158d948a6dd7f28386d7842))

### Bug Fixes

* **statistics:** cache facility and item keys for public result reads ([#317](https://www.github.com/asbjorjo/VeloTimer/issues/317)) ([6beb740](https://www.github.com/asbjorjo/VeloTimer/commit/6beb7404db155e8b533beaf454af79453e99f0ed))

<a name="2.1.0-alpha.146"></a>
## [2.1.0-alpha.146](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.146) (2026-12-03)

### Features

* **displays:** add a result threshold to info screen result panels ([#315](https://www.github.com/asbjorjo/VeloTimer/issues/315)) ([01187b2](https://www.github.com/asbjorjo/VeloTimer/commit/01187b24a98fa3f493558694576eecdea2c5b511))

<a name="2.1.0-alpha.145"></a>
## [2.1.0-alpha.145](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.145) (2026-12-03)

### Bug Fixes

* **statistics:** read info screen latest results from a (facility, item, time) index ([#314](https://www.github.com/asbjorjo/VeloTimer/issues/314)) ([4b8895d](https://www.github.com/asbjorjo/VeloTimer/commit/4b8895d1cd377d02664c5508cd24596761062999))

<a name="2.1.0-alpha.144"></a>
## [2.1.0-alpha.144](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.144) (2026-12-02)

### Features

* **timing:** accept messages from enrolled agents only (agent onboarding phase 5) ([#313](https://www.github.com/asbjorjo/VeloTimer/issues/313)) ([8037e11](https://www.github.com/asbjorjo/VeloTimer/commit/8037e11e2d62d1a9f708d119c14bd36f6321b51e))

<a name="2.1.0-alpha.143"></a>
## [2.1.0-alpha.143](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.143) (2026-12-02)

### Features

* **agent:** enroll agents and connect with refreshed Service Bus tokens ([#312](https://www.github.com/asbjorjo/VeloTimer/issues/312)) ([40023d2](https://www.github.com/asbjorjo/VeloTimer/commit/40023d2057a7beea20d841b242a93c24f1a1fd86))
* **timing:** enroll agents and issue scoped Service Bus tokens (agent onboarding phase 2) ([#310](https://www.github.com/asbjorjo/VeloTimer/issues/310)) ([30e990e](https://www.github.com/asbjorjo/VeloTimer/commit/30e990e20868285e76e2c2519271b381510192ba))

<a name="2.1.0-alpha.142"></a>
## [2.1.0-alpha.142](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.142) (2026-12-02)

### Features

* **timing:** reconcile per-agent control subscriptions (agent onboarding phase 3) ([#311](https://www.github.com/asbjorjo/VeloTimer/issues/311)) ([84c4259](https://www.github.com/asbjorjo/VeloTimer/commit/84c4259725fe4ec04fc3dad992eddb3a54122d1c))

<a name="2.1.0-alpha.141"></a>
## [2.1.0-alpha.141](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.141) (2026-12-02)

### Features

* **timing:** register agents and gate agent messages (agent onboarding phase 1) ([#309](https://www.github.com/asbjorjo/VeloTimer/issues/309)) ([ef11878](https://www.github.com/asbjorjo/VeloTimer/commit/ef118785e7c76c2f96c2e1bd65d4f005d7c497a8))

<a name="2.1.0-alpha.140"></a>
## [2.1.0-alpha.140](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.140) (2026-12-02)

### Features

* **charts:** scale replay processors to zero with KEDA ([#307](https://www.github.com/asbjorjo/VeloTimer/issues/307)) ([fd7221b](https://www.github.com/asbjorjo/VeloTimer/commit/fd7221be19e81912d6573956ca891a325c9adbb7))

<a name="2.1.0-alpha.139"></a>
## [2.1.0-alpha.139](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.139) (2026-12-02)

### Features

* **access:** let platform admins coach any rider without an invite ([#306](https://www.github.com/asbjorjo/VeloTimer/issues/306)) ([56feda9](https://www.github.com/asbjorjo/VeloTimer/commit/56feda986c9bd0c30d49a291be67971dd2002a7f))
* **timing:** route passing replays through a session-free replay lane ([#305](https://www.github.com/asbjorjo/VeloTimer/issues/305)) ([02f8a95](https://www.github.com/asbjorjo/VeloTimer/commit/02f8a95976dd6fdb0c53cc9eee7965b75dccd3b5))

<a name="2.1.0-alpha.138"></a>
## [2.1.0-alpha.138](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.138) (2026-12-02)

### Features

* **charts:** roll out services without losing their API backend ([#303](https://www.github.com/asbjorjo/VeloTimer/issues/303)) ([f04da41](https://www.github.com/asbjorjo/VeloTimer/commit/f04da4168c6b59aba6739ee048f95169a0e3683f))

<a name="2.1.0-alpha.137"></a>
## [2.1.0-alpha.137](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.137) (2026-12-02)

### Features

* **charts:** let clusters set processor session slots ([#301](https://www.github.com/asbjorjo/VeloTimer/issues/301)) ([584f2d0](https://www.github.com/asbjorjo/VeloTimer/commit/584f2d0d69750feae6d64f6995aca974c3340394))

<a name="2.1.0-alpha.136"></a>
## [2.1.0-alpha.136](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.136) (2026-12-02)

### Features

* **statistics:** show riders their personal bests, lap count and top 10 ([#300](https://www.github.com/asbjorjo/VeloTimer/issues/300)) ([4987c2a](https://www.github.com/asbjorjo/VeloTimer/commit/4987c2a0514a8fa7c75f465fd123baa578ab24a1))

<a name="2.1.0-alpha.135"></a>
## [2.1.0-alpha.135](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.135) (2026-12-02)

### Features

* **notifications:** hide notices automatically once seen ([#299](https://www.github.com/asbjorjo/VeloTimer/issues/299)) ([3588c3e](https://www.github.com/asbjorjo/VeloTimer/commit/3588c3e5320c58076a78824bf6c1b9e68e0739b8))

<a name="2.1.0-alpha.134"></a>
## [2.1.0-alpha.134](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.134) (2026-12-01)

### Features

* **statistics:** store integer keys for item, config, version and facility ([#298](https://www.github.com/asbjorjo/VeloTimer/issues/298)) ([56871eb](https://www.github.com/asbjorjo/VeloTimer/commit/56871eb174c4f5c08115eaa119052bdc2cf19d0f))

<a name="2.1.0-alpha.133"></a>
## [2.1.0-alpha.133](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.133) (2026-12-01)

### Features

* **statistics:** raise the riding session gap to one hour ([#295](https://www.github.com/asbjorjo/VeloTimer/issues/295)) ([aadb77c](https://www.github.com/asbjorjo/VeloTimer/commit/aadb77c613c30f42dedba9d68f486a48411ec332))

<a name="2.1.0-alpha.132"></a>
## [2.1.0-alpha.132](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.132) (2026-12-01)

### Bug Fixes

* **messaging:** purge delivered outbox messages after an hour ([#294](https://www.github.com/asbjorjo/VeloTimer/issues/294)) ([8cfc63d](https://www.github.com/asbjorjo/VeloTimer/commit/8cfc63dda9be2857468db3d71fa9d532fc678ea1))

<a name="2.1.0-alpha.131"></a>
## [2.1.0-alpha.131](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.131) (2026-12-01)

### Features

* **statistics:** keep only each session's best long Multi window ([#293](https://www.github.com/asbjorjo/VeloTimer/issues/293)) ([815a25c](https://www.github.com/asbjorjo/VeloTimer/commit/815a25cb5e1652d2e9f6e62dff5f6a1fdf735055))

<a name="2.1.0-alpha.130"></a>
## [2.1.0-alpha.130](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.130) (2026-12-01)

### Bug Fixes

* **statistics:** probe leaderboards per rider and keep only lap counters per hour ([#291](https://www.github.com/asbjorjo/VeloTimer/issues/291)) ([c957307](https://www.github.com/asbjorjo/VeloTimer/commit/c95730717cc1150bd6373f271318e13bcb559f36))

<a name="2.1.0-alpha.129"></a>
## [2.1.0-alpha.129](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.129) (2026-12-01)

### Features

* **statistics:** add admin database storage page ([#290](https://www.github.com/asbjorjo/VeloTimer/issues/290)) ([9b21f19](https://www.github.com/asbjorjo/VeloTimer/commit/9b21f195e0462d6b4a0ae77882660e3bf1e14895))

### Bug Fixes

* **statistics:** fast windowed leaderboards for info screens, stale panels over failures ([#289](https://www.github.com/asbjorjo/VeloTimer/issues/289)) ([444d9ad](https://www.github.com/asbjorjo/VeloTimer/commit/444d9add2684439fa076e4cd9693a1cd0ef8da39))
* **webui:** keep results speed and date readable on phones ([#288](https://www.github.com/asbjorjo/VeloTimer/issues/288)) ([b838248](https://www.github.com/asbjorjo/VeloTimer/commit/b838248dc1057b4284565a371b5e4e57cfb7ed27))

<a name="2.1.0-alpha.128"></a>
## [2.1.0-alpha.128](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.128) (2026-12-01)

### Bug Fixes

* **messaging:** batch outbox sends, add outbox backlog metrics, hold more rider sessions ([#287](https://www.github.com/asbjorjo/VeloTimer/issues/287)) ([66456e7](https://www.github.com/asbjorjo/VeloTimer/commit/66456e717ed4abdfd5f45e8640592989a2d61e6c))

<a name="2.1.0-alpha.127"></a>
## [2.1.0-alpha.127](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.127) (2026-12-01)

### Features

* **webui:** move linked accounts to the Account Security tab ([#285](https://www.github.com/asbjorjo/VeloTimer/issues/285)) ([5de1bc3](https://www.github.com/asbjorjo/VeloTimer/commit/5de1bc30ea5f53fdeb7c9aac112693b9fb27d059))

<a name="2.1.0-alpha.126"></a>
## [2.1.0-alpha.126](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.126) (2026-12-01)

### Features

* **access:** personal access tokens for live lap times (live feed phase 5) ([#284](https://www.github.com/asbjorjo/VeloTimer/issues/284)) ([e777f0c](https://www.github.com/asbjorjo/VeloTimer/commit/e777f0c4b0ef81e415ccadd7e17263506061b1a4))

<a name="2.1.0-alpha.125"></a>
## [2.1.0-alpha.125](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.125) (2026-12-01)

### Bug Fixes

* **statistics:** read all-time lap totals from trigger-kept running totals ([#283](https://www.github.com/asbjorjo/VeloTimer/issues/283)) ([ca86ce1](https://www.github.com/asbjorjo/VeloTimer/commit/ca86ce15c56d50a888f54b3511c51e40dedd0d32))

<a name="2.1.0-alpha.124"></a>
## [2.1.0-alpha.124](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.124) (2026-12-01)

### Features

* **webui:** show distances over 100 km without decimals ([#280](https://www.github.com/asbjorjo/VeloTimer/issues/280)) ([16277d3](https://www.github.com/asbjorjo/VeloTimer/commit/16277d39865df2a9aa0d14a62301bba5d5816924))

### Bug Fixes

* **webui:** visible facilities for signed-out visitors and a disabled label for admins ([#281](https://www.github.com/asbjorjo/VeloTimer/issues/281)) ([96bd667](https://www.github.com/asbjorjo/VeloTimer/commit/96bd667bcba1d59ba960306cc2e2c847e25b43ff))

<a name="2.1.0-alpha.123"></a>
## [2.1.0-alpha.123](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.123) (2026-12-01)

### Features

* **displays:** show an inactive page while Info screens is off ([#276](https://www.github.com/asbjorjo/VeloTimer/issues/276)) ([7000626](https://www.github.com/asbjorjo/VeloTimer/commit/70006260a3f3aa3adca49300872b31109d63b9ed))

<a name="2.1.0-alpha.122"></a>
## [2.1.0-alpha.122](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.122) (2026-12-01)

### Features

* **statistics:** hide facilities without Website (facility subscriptions phase 2) ([#272](https://www.github.com/asbjorjo/VeloTimer/issues/272)) ([9449032](https://www.github.com/asbjorjo/VeloTimer/commit/9449032becdee7c9b0184e525729da4cd633454e))
* **webui:** show distances over 10 km in kilometres ([#274](https://www.github.com/asbjorjo/VeloTimer/issues/274)) ([bacb17d](https://www.github.com/asbjorjo/VeloTimer/commit/bacb17d9dae06f655ea0002dca78e1b1d9fdd9fe))

### Bug Fixes

* **platform:** finish PostgreSQL 18 restrict and microsecond audits ([#275](https://www.github.com/asbjorjo/VeloTimer/issues/275)) ([15900a3](https://www.github.com/asbjorjo/VeloTimer/commit/15900a3ca8c8c188731c97e1b46ace05b7d56c14))

<a name="2.1.0-alpha.121"></a>
## [2.1.0-alpha.121](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.121) (2026-12-01)

### Bug Fixes

* **platform:** run integration tests in CI and fix what they expose ([#268](https://www.github.com/asbjorjo/VeloTimer/issues/268)) ([4ab63b7](https://www.github.com/asbjorjo/VeloTimer/commit/4ab63b7edccfd7fcae60326449f8b954f443dc4d))

<a name="2.1.0-alpha.120"></a>
## [2.1.0-alpha.120](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.120) (2026-12-01)

### Features

* **facilities:** add manual facility subscriptions (phase 1) ([#267](https://www.github.com/asbjorjo/VeloTimer/issues/267)) ([d331f7d](https://www.github.com/asbjorjo/VeloTimer/commit/d331f7d46a96888d39a219ed462a3a4cfd1c8689))

### Bug Fixes

* **ci:** pass repository secrets to the development publish workflow ([#271](https://www.github.com/asbjorjo/VeloTimer/issues/271)) ([fe8e68d](https://www.github.com/asbjorjo/VeloTimer/commit/fe8e68d9811fc3f5648c2d71d73ed8a8da376c5a))

<a name="2.1.0-alpha.119"></a>
## [2.1.0-alpha.119](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.119) (2026-12-01)

### Features

* **statistics:** serve Swagger UI on the dev cluster ([#262](https://www.github.com/asbjorjo/VeloTimer/issues/262)) ([6520582](https://www.github.com/asbjorjo/VeloTimer/commit/6520582a16ff01cea117f86082f90c3bef99166f))

<a name="2.1.0-alpha.118"></a>
## [2.1.0-alpha.118](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.118) (2026-12-01)

### Features

* **displays:** show the updated time on the left of the info screen footer ([#261](https://www.github.com/asbjorjo/VeloTimer/issues/261)) ([67f1ee9](https://www.github.com/asbjorjo/VeloTimer/commit/67f1ee9dfa6fa436c246b761b643e1559fcde439))

<a name="2.1.0-alpha.117"></a>
## [2.1.0-alpha.117](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.117) (2026-12-01)

### Features

* **access:** let managers grant directly to existing users ([#260](https://www.github.com/asbjorjo/VeloTimer/issues/260)) ([e61813b](https://www.github.com/asbjorjo/VeloTimer/commit/e61813bcd91449e3331bc44cae9ee01035e57709))

<a name="2.1.0-alpha.116"></a>
## [2.1.0-alpha.116](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.116) (2026-12-01)

### Features

* **displays:** light or dark header and footer background on info screens ([#258](https://www.github.com/asbjorjo/VeloTimer/issues/258)) ([b54cb2f](https://www.github.com/asbjorjo/VeloTimer/commit/b54cb2f3dcc88b5694ec3fc76ce3a9eb2a5a3ba8))
* **webui:** show yesterday on Today until today has activity ([#259](https://www.github.com/asbjorjo/VeloTimer/issues/259)) ([5846c39](https://www.github.com/asbjorjo/VeloTimer/commit/5846c3938ac5e8a9edd7bd05db3277cbc9470a52))

<a name="2.1.0-alpha.115"></a>
## [2.1.0-alpha.115](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.115) (2026-12-01)

### Features

* **statistics:** third-party access to live lap times ([#257](https://www.github.com/asbjorjo/VeloTimer/issues/257)) ([1b93100](https://www.github.com/asbjorjo/VeloTimer/commit/1b9310001c2ee0a4fe5cd2e1ce666a646879dc65))

<a name="2.1.0-alpha.114"></a>
## [2.1.0-alpha.114](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.114) (2026-11-30)

### Features

* **statistics:** coach live streams and Squad live page ([#256](https://www.github.com/asbjorjo/VeloTimer/issues/256)) ([cb831b0](https://www.github.com/asbjorjo/VeloTimer/commit/cb831b0edea16e78837c63e54ce38c7f2c6049e1))

<a name="2.1.0-alpha.113"></a>
## [2.1.0-alpha.113](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.113) (2026-11-30)

### Features

* **webui:** live page with lap times and spoken pacing callouts ([#255](https://www.github.com/asbjorjo/VeloTimer/issues/255)) ([a82aa71](https://www.github.com/asbjorjo/VeloTimer/commit/a82aa714442c5e1895e76eabf6b4dd055c2cde02))

<a name="2.1.0-alpha.112"></a>
## [2.1.0-alpha.112](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.112) (2026-11-30)

### Features

* **statistics:** live rider lap times plan and phase 1 stream ([#252](https://www.github.com/asbjorjo/VeloTimer/issues/252)) ([46bb99c](https://www.github.com/asbjorjo/VeloTimer/commit/46bb99c337169388a834bdabf3e2e219d827cd82))

<a name="2.1.0-alpha.111"></a>
## [2.1.0-alpha.111](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.111) (2026-11-30)

### Features

* **webui:** expandable session sets with their chart and results ([#250](https://www.github.com/asbjorjo/VeloTimer/issues/250)) ([b57f685](https://www.github.com/asbjorjo/VeloTimer/commit/b57f685e3a96d9308f110d0a0e4eaf637c8c76c9))

<a name="2.1.0-alpha.110"></a>
## [2.1.0-alpha.110](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.110) (2026-11-30)

### Bug Fixes

* **webui:** stop editor drawers getting stuck after clicking outside ([#248](https://www.github.com/asbjorjo/VeloTimer/issues/248)) ([5f9a351](https://www.github.com/asbjorjo/VeloTimer/commit/5f9a351ade8979c1c24f5a7b9a2d90744147c6bc))

<a name="2.1.0-alpha.109"></a>
## [2.1.0-alpha.109](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.109) (2026-11-30)

### Features

* **notifications:** pick notice recipients and roles instead of typing raw values ([#247](https://www.github.com/asbjorjo/VeloTimer/issues/247)) ([4f65596](https://www.github.com/asbjorjo/VeloTimer/commit/4f65596ee29aa5342e81001d0448b811b924117b))

<a name="2.1.0-alpha.108"></a>
## [2.1.0-alpha.108](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.108) (2026-11-30)

### Features

* **webui:** show today's most laps as a tile in Today's best ([#245](https://www.github.com/asbjorjo/VeloTimer/issues/245)) ([cd1b0f1](https://www.github.com/asbjorjo/VeloTimer/commit/cd1b0f1f4a768685a48af2db83e97b6745f4aa49))

### Bug Fixes

* **webui:** place pursuit lines mid-straight in the course layout drawing ([#246](https://www.github.com/asbjorjo/VeloTimer/issues/246)) ([33a94fb](https://www.github.com/asbjorjo/VeloTimer/commit/33a94fb9de069e83f1f62cceef3618e46f563db8))

<a name="2.1.0-alpha.107"></a>
## [2.1.0-alpha.107](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.107) (2026-11-30)

### Features

* **webui:** rank today's riders by lap count or distance on Today ([#244](https://www.github.com/asbjorjo/VeloTimer/issues/244)) ([b3d791e](https://www.github.com/asbjorjo/VeloTimer/commit/b3d791e6cb930460d5de4aead4bd6b22c58861b6))

<a name="2.1.0-alpha.106"></a>
## [2.1.0-alpha.106](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.106) (2026-11-30)

### Features

* **webui:** add a user-facing What's new list to About VeloTime ([#242](https://www.github.com/asbjorjo/VeloTimer/issues/242)) ([bbb989f](https://www.github.com/asbjorjo/VeloTimer/commit/bbb989f63500fdcd80a1e57d038f3175fc1a9709))

<a name="2.1.0-alpha.105"></a>
## [2.1.0-alpha.105](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.105) (2026-11-30)

### Features

* **webui:** download riding sessions as FIT and TCX files ([#240](https://www.github.com/asbjorjo/VeloTimer/issues/240)) ([4e4081e](https://www.github.com/asbjorjo/VeloTimer/commit/4e4081e0a85097e8e5a903bbd80f1e08ba534cdb))

### Bug Fixes

* **platform:** align the Export library version with the release ([#241](https://www.github.com/asbjorjo/VeloTimer/issues/241)) ([cb85178](https://www.github.com/asbjorjo/VeloTimer/commit/cb8517883309e6f602ebd3a5e624b690884d6d3f))

<a name="2.1.0-alpha.104"></a>
## [2.1.0-alpha.104](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.104) (2026-11-30)

### Features

* **displays:** add start and end times to custom display periods ([#239](https://www.github.com/asbjorjo/VeloTimer/issues/239)) ([07980d4](https://www.github.com/asbjorjo/VeloTimer/commit/07980d44832659f817e98b4054e531570cfc7545))
* **profiles:** let users choose a numeric date format ([#238](https://www.github.com/asbjorjo/VeloTimer/issues/238)) ([de33e14](https://www.github.com/asbjorjo/VeloTimer/commit/de33e1417016fe2b3818cd4b3ecdddea6493cff4))

<a name="2.1.0-alpha.103"></a>
## [2.1.0-alpha.103](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.103) (2026-11-30)

### Bug Fixes

* **webui:** drop the slow last-30-days table from the front page ([#237](https://www.github.com/asbjorjo/VeloTimer/issues/237)) ([6e6c932](https://www.github.com/asbjorjo/VeloTimer/commit/6e6c932b8176de841f030d715ef9abe1a0b30886))

<a name="2.1.0-alpha.102"></a>
## [2.1.0-alpha.102](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.102) (2026-11-30)

### Features

* **profiles:** let users choose a 12- or 24-hour clock ([#235](https://www.github.com/asbjorjo/VeloTimer/issues/235)) ([34695ec](https://www.github.com/asbjorjo/VeloTimer/commit/34695ece29d5ae1ab5f8bc350589d49deb7b2daf))

### Bug Fixes

* **access:** read the user directory with the frontend service account ([#234](https://www.github.com/asbjorjo/VeloTimer/issues/234)) ([d4dd9b4](https://www.github.com/asbjorjo/VeloTimer/commit/d4dd9b4ddd856226c0ea2819cb2c8d1828709557))
* **webui:** leave invalid efforts out of the session speed chart ([#236](https://www.github.com/asbjorjo/VeloTimer/issues/236)) ([d053393](https://www.github.com/asbjorjo/VeloTimer/commit/d053393f4c25b6ba51501d32bfe315b1be8ea340))

<a name="2.1.0-alpha.101"></a>
## [2.1.0-alpha.101](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.101) (2026-11-30)

### Features

* **access:** replace Keycloak roles with Access grants (access phases 1-4) ([#218](https://www.github.com/asbjorjo/VeloTimer/issues/218)) ([0256203](https://www.github.com/asbjorjo/VeloTimer/commit/02562032dd7d0faada0a1c6e4783c3773b2d3718))

<a name="2.1.0-alpha.100"></a>
## [2.1.0-alpha.100](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.100) (2026-11-30)

### Bug Fixes

* **charts:** run bootstrap as a hook after schema migrations ([#232](https://www.github.com/asbjorjo/VeloTimer/issues/232)) ([d7ce8d9](https://www.github.com/asbjorjo/VeloTimer/commit/d7ce8d95bd3b8f5c449d36240a3540a6749c1d88))

<a name="2.1.0-alpha.99"></a>
## [2.1.0-alpha.99](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.99) (2026-11-30)

### Bug Fixes

* **webui:** make Results app bar link navigate and dock admin rail beside content ([#230](https://www.github.com/asbjorjo/VeloTimer/issues/230)) ([7ead815](https://www.github.com/asbjorjo/VeloTimer/commit/7ead81592cbf2955b28813b98cca28adc4176e9a))

<a name="2.1.0-alpha.98"></a>
## [2.1.0-alpha.98](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.98) (2026-11-30)

### Bug Fixes

* **statistics:** make the Hall of Fame index migration re-runnable ([#229](https://www.github.com/asbjorjo/VeloTimer/issues/229)) ([fd0c5d1](https://www.github.com/asbjorjo/VeloTimer/commit/fd0c5d1d6d330e4570c6f75592b9e1a7f027714c))

<a name="2.1.0-alpha.97"></a>
## [2.1.0-alpha.97](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.97) (2026-11-30)

### Features

* **facilities:** give each facility its own time zone ([#226](https://www.github.com/asbjorjo/VeloTimer/issues/226)) ([77cf455](https://www.github.com/asbjorjo/VeloTimer/commit/77cf455371c06cb23e5b0f58a1b0ffc28c992701))

### Bug Fixes

* **build:** align Ui.Tokens version with the other projects ([#228](https://www.github.com/asbjorjo/VeloTimer/issues/228)) ([0b97aff](https://www.github.com/asbjorjo/VeloTimer/commit/0b97aff8140ebd803b4bf9f5b4ef78d3f5a40d1d))
* **statistics:** scope course config recomputes to the changed facility ([#223](https://www.github.com/asbjorjo/VeloTimer/issues/223)) ([bed9949](https://www.github.com/asbjorjo/VeloTimer/commit/bed9949d666278c183e52a58b761fa266ccd1cda))
* **statistics:** tolerate a missing time_end index in the Hall of Fame migration ([#227](https://www.github.com/asbjorjo/VeloTimer/issues/227)) ([e97f232](https://www.github.com/asbjorjo/VeloTimer/commit/e97f23218a7efa96cd7e412c03197640f13bad82))

<a name="2.1.0-alpha.96"></a>
## [2.1.0-alpha.96](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.96) (2026-11-30)

### Features

* **profiles:** save the theme mode to the signed-in account ([#225](https://www.github.com/asbjorjo/VeloTimer/issues/225)) ([ef6a8af](https://www.github.com/asbjorjo/VeloTimer/commit/ef6a8af23c1c4c1d58ce4c6d5fcc63b7a21a8488))

<a name="2.1.0-alpha.95"></a>
## [2.1.0-alpha.95](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.95) (2026-11-30)

### Bug Fixes

* **webui:** keep rider session tables inside the viewport ([#222](https://www.github.com/asbjorjo/VeloTimer/issues/222)) ([9d51e26](https://www.github.com/asbjorjo/VeloTimer/commit/9d51e26e46eb59fba67cc72ef3c9d3b0fd9ea3b3))

<a name="2.1.0-alpha.94"></a>
## [2.1.0-alpha.94](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.94) (2026-11-29)

### Features

* **webui:** basic info screens without JavaScript at /display/{slug}/basic ([#215](https://www.github.com/asbjorjo/VeloTimer/issues/215)) ([bc886b3](https://www.github.com/asbjorjo/VeloTimer/commit/bc886b3e4739d6ef144bfe3d455ff01e9087fdaa))

<a name="2.1.0-alpha.93"></a>
## [2.1.0-alpha.93](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.93) (2026-11-29)

### Features

* **displays:** info screens with live statistics, admin editor and dev seeds ([#214](https://www.github.com/asbjorjo/VeloTimer/issues/214)) ([00eb11b](https://www.github.com/asbjorjo/VeloTimer/commit/00eb11b0a44abf116c5d0c81aa7abb34168e6049))

<a name="2.1.0-alpha.92"></a>
## [2.1.0-alpha.92](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.92) (2026-11-29)

### Features

* **displays:** add the Displays service and Statistics info-screen reads ([#210](https://www.github.com/asbjorjo/VeloTimer/issues/210)) ([06faef6](https://www.github.com/asbjorjo/VeloTimer/commit/06faef603f4c880563fab87711e008228609b290))

### Bug Fixes

* **displays:** align displays project versions with the release ([#212](https://www.github.com/asbjorjo/VeloTimer/issues/212)) ([61f7116](https://www.github.com/asbjorjo/VeloTimer/commit/61f7116f2d5a3386f7444e19a116f0cd2e13c4b9))
* **webui:** make the account menu open and keep the app bar usable on phones ([#211](https://www.github.com/asbjorjo/VeloTimer/issues/211)) ([53996f3](https://www.github.com/asbjorjo/VeloTimer/commit/53996f3a77a178077d77e25b3f6e04dde2dbc663))

<a name="2.1.0-alpha.91"></a>
## [2.1.0-alpha.91](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.91) (2026-11-29)

### Bug Fixes

* **webui:** order Today's best results lap first using item distances ([#209](https://www.github.com/asbjorjo/VeloTimer/issues/209)) ([79a5171](https://www.github.com/asbjorjo/VeloTimer/commit/79a5171f916fb46c4c932e2fed5d963579383c58))

<a name="2.1.0-alpha.90"></a>
## [2.1.0-alpha.90](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.90) (2026-11-29)

### Features

* **agent:** add a Docker Compose deployment for the legacy agent ([#205](https://www.github.com/asbjorjo/VeloTimer/issues/205)) ([47eeb29](https://www.github.com/asbjorjo/VeloTimer/commit/47eeb29fdc099010159a8eb7c3898e0f48d5467e))

<a name="2.1.0-alpha.89"></a>
## [2.1.0-alpha.89](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.89) (2026-11-29)

### Bug Fixes

* **facilities:** start immediate timing links on the whole minute ([#204](https://www.github.com/asbjorjo/VeloTimer/issues/204)) ([63f5f99](https://www.github.com/asbjorjo/VeloTimer/commit/63f5f999cdba0e5fd1cf1e751038e903fc8195ea))

<a name="2.1.0-alpha.88"></a>
## [2.1.0-alpha.88](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.88) (2026-11-29)

### Features

* **webui:** restyle the language selector as an app bar pill menu ([#203](https://www.github.com/asbjorjo/VeloTimer/issues/203)) ([2023e15](https://www.github.com/asbjorjo/VeloTimer/commit/2023e15bf51fdff0440b9c6d291a7c81d0587bf6))

<a name="2.1.0-alpha.87"></a>
## [2.1.0-alpha.87](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.87) (2026-11-29)

### Features

* **webui:** list statistics items lap first, then by increasing distance ([#202](https://www.github.com/asbjorjo/VeloTimer/issues/202)) ([13255c0](https://www.github.com/asbjorjo/VeloTimer/commit/13255c069fe4d9cf8d65111828f083be6378e1d9))

<a name="2.1.0-alpha.86"></a>
## [2.1.0-alpha.86](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.86) (2026-11-29)

### Bug Fixes

* **webui:** keep the timing point editor open across layout re-renders ([#201](https://www.github.com/asbjorjo/VeloTimer/issues/201)) ([445d092](https://www.github.com/asbjorjo/VeloTimer/commit/445d092f996f7211c1ba9b7d1c373313f3e61704))

<a name="2.1.0-alpha.85"></a>
## [2.1.0-alpha.85](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.85) (2026-11-29)

### Bug Fixes

* **charts:** give module APIs http endpoints for reference checks ([#200](https://www.github.com/asbjorjo/VeloTimer/issues/200)) ([d677696](https://www.github.com/asbjorjo/VeloTimer/commit/d677696ed403c909de5bf35a3bc8311b1ce04952))

<a name="2.1.0-alpha.84"></a>
## [2.1.0-alpha.84](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.84) (2026-11-29)

### Bug Fixes

* **webui:** list unassigned installations in the admin lookup ([#199](https://www.github.com/asbjorjo/VeloTimer/issues/199)) ([e308467](https://www.github.com/asbjorjo/VeloTimer/commit/e3084679e462e79626295a2cc59488ce6fe26fe2))

<a name="2.1.0-alpha.83"></a>
## [2.1.0-alpha.83](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.83) (2026-11-29)

### Bug Fixes

* **agent:** reference EF Core directly so agents ship the version they compile against ([#198](https://www.github.com/asbjorjo/VeloTimer/issues/198)) ([50b1400](https://www.github.com/asbjorjo/VeloTimer/commit/50b14002518201f4a268a85d0b97c8c908a95892))

<a name="2.1.0-alpha.82"></a>
## [2.1.0-alpha.82](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.82) (2026-11-29)

### Features

* **webui:** add cookie consent policy, Privacy page and a disabled consent banner ([#197](https://www.github.com/asbjorjo/VeloTimer/issues/197)) ([a914794](https://www.github.com/asbjorjo/VeloTimer/commit/a914794ec27a3f32ebe2b3efd14aa4df89299ef3))

### Bug Fixes

* **agent:** use the aspnet base image for agent containers ([#196](https://www.github.com/asbjorjo/VeloTimer/issues/196)) ([c787221](https://www.github.com/asbjorjo/VeloTimer/commit/c7872217321c6a81d89c0d4bc0394b6fe160fd31))

<a name="2.1.0-alpha.81"></a>
## [2.1.0-alpha.81](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.81) (2026-11-29)

### Bug Fixes

* **webui:** show today's fastest lap in the Today hero ([#195](https://www.github.com/asbjorjo/VeloTimer/issues/195)) ([0df4b13](https://www.github.com/asbjorjo/VeloTimer/commit/0df4b13def9c55c6bfd5a6b356cb37a5484d2759))

<a name="2.1.0-alpha.80"></a>
## [2.1.0-alpha.80](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.80) (2026-11-29)

### Bug Fixes

* **webui:** show speed as the headline on the Hall of Fame lap podium ([#194](https://www.github.com/asbjorjo/VeloTimer/issues/194)) ([203845f](https://www.github.com/asbjorjo/VeloTimer/commit/203845f23b7723c386e9e9e4e31c6634df361ccd))

<a name="2.1.0-alpha.79"></a>
## [2.1.0-alpha.79](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.79) (2026-11-29)

### Features

* **webui:** rebuild the notification admin editor ([#192](https://www.github.com/asbjorjo/VeloTimer/issues/192)) ([3998e2a](https://www.github.com/asbjorjo/VeloTimer/commit/3998e2abf1fb305b3bf6f6ea8dac01f81d4e4ff2))

<a name="2.1.0-alpha.78"></a>
## [2.1.0-alpha.78](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.78) (2026-11-29)

### Features

* **webui:** redesign phase 5, admin area ([#191](https://www.github.com/asbjorjo/VeloTimer/issues/191)) ([307265a](https://www.github.com/asbjorjo/VeloTimer/commit/307265a21cc145c286e30a84398d0767b51bad58))

<a name="2.1.0-alpha.77"></a>
## [2.1.0-alpha.77](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.77) (2026-11-29)

### Features

* **agent:** add VeloTimer v1 legacy replay agent ([#173](https://www.github.com/asbjorjo/VeloTimer/issues/173)) ([e9fcf64](https://www.github.com/asbjorjo/VeloTimer/commit/e9fcf64508eb4461f462fe0c7b787c251a01f14f))
* **notifications:** add bell and banner with cookie hides and prerender ([#190](https://www.github.com/asbjorjo/VeloTimer/issues/190)) ([e587c6e](https://www.github.com/asbjorjo/VeloTimer/commit/e587c6e9f96c68f56dc128cb9f069c166eab1528))

<a name="2.1.0-alpha.76"></a>
## [2.1.0-alpha.76](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.76) (2026-11-29)

### Features

* **webui:** redesign phase 4, rider area and home facility ([#189](https://www.github.com/asbjorjo/VeloTimer/issues/189)) ([470f069](https://www.github.com/asbjorjo/VeloTimer/commit/470f0699857d52be9a11b0d6bf7981efe058c02b))

<a name="2.1.0-alpha.75"></a>
## [2.1.0-alpha.75](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.75) (2026-11-29)

### Bug Fixes

* **statistics:** apply undated course point edits to all history ([#188](https://www.github.com/asbjorjo/VeloTimer/issues/188)) ([fd54aa6](https://www.github.com/asbjorjo/VeloTimer/commit/fd54aa69aea7ee1c09cfeefd3a588fc9dbbb02a3))

<a name="2.1.0-alpha.74"></a>
## [2.1.0-alpha.74](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.74) (2026-11-29)

### Features

* **webui:** Today home, All results and Hall of Fame podium (redesign phase 3) ([#186](https://www.github.com/asbjorjo/VeloTimer/issues/186)) ([fe1b5cd](https://www.github.com/asbjorjo/VeloTimer/commit/fe1b5cda7a3bb767fe6aa5348cbd61e03b0261ae))

<a name="2.1.0-alpha.73"></a>
## [2.1.0-alpha.73](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.73) (2026-11-29)

### Features

* **webui:** add rider session pages on the shared components ([#185](https://www.github.com/asbjorjo/VeloTimer/issues/185)) ([ed20739](https://www.github.com/asbjorjo/VeloTimer/commit/ed20739af9a5caac7bd888e9f25d48980bd6c4a0))

<a name="2.1.0-alpha.72"></a>
## [2.1.0-alpha.72](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.72) (2026-11-29)

### Features

* **webui:** shared page, table and state components (redesign phase 2) ([#183](https://www.github.com/asbjorjo/VeloTimer/issues/183)) ([a6f6bef](https://www.github.com/asbjorjo/VeloTimer/commit/a6f6bef1117f14fcffa081d8d1f0db3cdb746eef))

<a name="2.1.0-alpha.71"></a>
## [2.1.0-alpha.71](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.71) (2026-11-29)

### Features

* **webui:** track-lines theme and three-area app shell (redesign phase 1) ([#181](https://www.github.com/asbjorjo/VeloTimer/issues/181)) ([b301270](https://www.github.com/asbjorjo/VeloTimer/commit/b30127056f50d1809090ba2764187cec520bb05e))

<a name="2.1.0-alpha.70"></a>
## [2.1.0-alpha.70](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.70) (2026-11-29)

### Features

* **statistics:** add rider session owner, moving time and session API ([#176](https://www.github.com/asbjorjo/VeloTimer/issues/176)) ([9612470](https://www.github.com/asbjorjo/VeloTimer/commit/96124709510c5a00567f3126c189c5594c90b860))

<a name="2.1.0-alpha.69"></a>
## [2.1.0-alpha.69](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.69) (2026-11-28)

### Features

* **statistics:** persist riding sessions in the recompute ([#175](https://www.github.com/asbjorjo/VeloTimer/issues/175)) ([6cc842f](https://www.github.com/asbjorjo/VeloTimer/commit/6cc842f5ca760fbee043a9ecbf8a1ed97db16fcd))

<a name="2.1.0-alpha.68"></a>
## [2.1.0-alpha.68](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.68) (2026-11-28)

### Features

* **webui:** replace IDs in the admin UI with name pickers and labels ([#174](https://www.github.com/asbjorjo/VeloTimer/issues/174)) ([33f7eaf](https://www.github.com/asbjorjo/VeloTimer/commit/33f7eaf26a6955015f474ea4f44dbc43c452b65d))

<a name="2.1.0-alpha.67"></a>
## [2.1.0-alpha.67](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.67) (2026-11-28)

### Bug Fixes

* **webui:** cache statistics configurations in a serializable snapshot ([#172](https://www.github.com/asbjorjo/VeloTimer/issues/172)) ([8c98d41](https://www.github.com/asbjorjo/VeloTimer/commit/8c98d4180f9f2c256bd2736da0994fb71b4232a6))

<a name="2.1.0-alpha.66"></a>
## [2.1.0-alpha.66](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.66) (2026-11-28)

### Features

* **agent:** report source loss, timeouts and rejected records in source replays ([#171](https://www.github.com/asbjorjo/VeloTimer/issues/171)) ([64a14ae](https://www.github.com/asbjorjo/VeloTimer/commit/64a14ae591d11a9f509370326e84ff39cc032193))

<a name="2.1.0-alpha.65"></a>
## [2.1.0-alpha.65](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.65) (2026-11-28)

### Features

* **agent:** reject passing replays while the agent is paused ([#170](https://www.github.com/asbjorjo/VeloTimer/issues/170)) ([3d5cb28](https://www.github.com/asbjorjo/VeloTimer/commit/3d5cb28e5ec488d98191e0464bc60502fdc37ba3))

<a name="2.1.0-alpha.64"></a>
## [2.1.0-alpha.64](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.64) (2026-11-28)

### Features

* **agent:** passing replay phase 3, replays from the timing source ([#169](https://www.github.com/asbjorjo/VeloTimer/issues/169)) ([1a021ba](https://www.github.com/asbjorjo/VeloTimer/commit/1a021ba99cceea3454d921133a0deb886d17c68c))

<a name="2.1.0-alpha.63"></a>
## [2.1.0-alpha.63](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.63) (2026-11-28)

### Features

* **webui:** add admin loop health pages with charts ([#167](https://www.github.com/asbjorjo/VeloTimer/issues/167)) ([5971853](https://www.github.com/asbjorjo/VeloTimer/commit/5971853c168d11abdbeca04e1ba3fcd55bdf1902))

<a name="2.1.0-alpha.62"></a>
## [2.1.0-alpha.62](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.62) (2026-11-28)

### Features

* **timing:** add admin loop health API, client and BFF routes ([#166](https://www.github.com/asbjorjo/VeloTimer/issues/166)) ([cc6e851](https://www.github.com/asbjorjo/VeloTimer/commit/cc6e8516582ec7c0f85db253660e8c4dafeb8d18))

<a name="2.1.0-alpha.61"></a>
## [2.1.0-alpha.61](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.61) (2026-11-28)

### Features

* **timing:** add loop health gauges and runbook ([#165](https://www.github.com/asbjorjo/VeloTimer/issues/165)) ([d311147](https://www.github.com/asbjorjo/VeloTimer/commit/d3111473b853ebc653b6d0ffa3ea2e3011dcdbdb))

<a name="2.1.0-alpha.60"></a>
## [2.1.0-alpha.60](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.60) (2026-11-28)

### Features

* **timing:** store loop status history and passing signal values ([#164](https://www.github.com/asbjorjo/VeloTimer/issues/164)) ([773b5da](https://www.github.com/asbjorjo/VeloTimer/commit/773b5da0bbbf2f2ddbd8033d4b6c0d6c79485d94))

<a name="2.1.0-alpha.59"></a>
## [2.1.0-alpha.59](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.59) (2026-11-28)

### Features

* **agent:** passing replay phase 2, AgentStore replays end to end ([#163](https://www.github.com/asbjorjo/VeloTimer/issues/163)) ([a8629ca](https://www.github.com/asbjorjo/VeloTimer/commit/a8629ca5ecb62e0708c6954f3ce68e5dd01935dc))

<a name="2.1.0-alpha.58"></a>
## [2.1.0-alpha.58](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.58) (2026-11-28)

### Features

* **agent:** add optional loop status and passing signal fields ([#156](https://www.github.com/asbjorjo/VeloTimer/issues/156)) ([09e4aaf](https://www.github.com/asbjorjo/VeloTimer/commit/09e4aafb1d276c5f82d00a360fede298cd0752e0))
* **agent:** passing replay phase 1, agent capability reports and control topic ([#157](https://www.github.com/asbjorjo/VeloTimer/issues/157)) ([8705dd2](https://www.github.com/asbjorjo/VeloTimer/commit/8705dd2a32b2354cdb57500a16778239bd9ca86b))

<a name="2.1.0-alpha.57"></a>
## [2.1.0-alpha.57](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.57) (2026-11-28)

### Features

* **agents:** add add-ef-migration skill ([1882089](https://www.github.com/asbjorjo/VeloTimer/commit/188208930f2860f7070cf5e7d678160ffcc35e35))
* **agents:** add add-message-event skill ([3df5740](https://www.github.com/asbjorjo/VeloTimer/commit/3df5740c6acb0412902b13fb5ab5fdaed21aafb4))
* **agents:** add Planner agent for research notes and plans ([40fa9d8](https://www.github.com/asbjorjo/VeloTimer/commit/40fa9d8e900c901041a073080cc72df075cd07c1))
* **agents:** add run-and-verify-ui skill ([b10d541](https://www.github.com/asbjorjo/VeloTimer/commit/b10d5419dc722657b220fc7ddd0c580121f141b2))
* **agents:** add run-tests-locally skill with PostgreSQL helper ([8d7f8e1](https://www.github.com/asbjorjo/VeloTimer/commit/8d7f8e19d0e46cb46e8cc2defc5b1429b8cf5be5))
* **agents:** add update-api-contract skill ([552be90](https://www.github.com/asbjorjo/VeloTimer/commit/552be90f5c1c7a8ff6683100bf622b727e0d7ade))
* **agents:** add validate-charts skill ([df3c955](https://www.github.com/asbjorjo/VeloTimer/commit/df3c955ee9603851a857f98fa28080d7e04d7ce4))
* **agents:** load repository instructions and specialists in Claude Code ([6c2dac2](https://www.github.com/asbjorjo/VeloTimer/commit/6c2dac2fcd3416b2971fc9f339cc36c423eb3c24))

<a name="2.1.0-alpha.56"></a>
## [2.1.0-alpha.56](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.56) (2026-11-28)

### Features

* **statistics:** recompute operations, backlog metrics and DLQ alerts (replay-safe Phase 5) ([#152](https://www.github.com/asbjorjo/VeloTimer/issues/152)) ([49af510](https://www.github.com/asbjorjo/VeloTimer/commit/49af5108c581818d988336655409656930a4afde))

<a name="2.1.0-alpha.55"></a>
## [2.1.0-alpha.55](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.55) (2026-11-27)

### Features

* **statistics:** dated installation assignments and config versions (replay-safe Phase 4) ([#150](https://www.github.com/asbjorjo/VeloTimer/issues/150)) ([a4bcafc](https://www.github.com/asbjorjo/VeloTimer/commit/a4bcafc0944e184431c52689dedc94e177741174))

<a name="2.1.0-alpha.54"></a>
## [2.1.0-alpha.54](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.54) (2026-11-27)

### Features

* **facilities:** time-bound course layouts and config change recompute (replay-safe Phase 3) ([#149](https://www.github.com/asbjorjo/VeloTimer/issues/149)) ([f2198e3](https://www.github.com/asbjorjo/VeloTimer/commit/f2198e3d46069a6fdb4ed75a18d23865071f924e))

<a name="2.1.0-alpha.53"></a>
## [2.1.0-alpha.53](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.53) (2026-11-27)

### Bug Fixes

* **timing:** resolve transponders by ProChip transponder type ([#146](https://www.github.com/asbjorjo/VeloTimer/issues/146)) ([fd7965a](https://www.github.com/asbjorjo/VeloTimer/commit/fd7965aff6724768976e437f56e830a02c0c3b0f))

<a name="2.1.0-alpha.52"></a>
## [2.1.0-alpha.52](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.52) (2026-11-27)

### Features

* **agent:** add deterministic UUIDv5 passing ID helper and hardware passing ID ([#143](https://www.github.com/asbjorjo/VeloTimer/issues/143)) ([3c41196](https://www.github.com/asbjorjo/VeloTimer/commit/3c411963952c6746515948ebddde20940d1ec45a))

<a name="2.1.0-alpha.51"></a>
## [2.1.0-alpha.51](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.51) (2026-11-27)

### Features

* **statistics:** recompute samples and entries from passing facts (replay-safe Phase 2) ([#142](https://www.github.com/asbjorjo/VeloTimer/issues/142)) ([32445e9](https://www.github.com/asbjorjo/VeloTimer/commit/32445e9b27998a0bbde781f36663b9135afda8ea))

<a name="2.1.0-alpha.50"></a>
## [2.1.0-alpha.50](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.50) (2026-11-27)

### Features

* **timing:** record passings as idempotent facts with an outbox event (replay-safe Phase 1) ([#138](https://www.github.com/asbjorjo/VeloTimer/issues/138)) ([a234f13](https://www.github.com/asbjorjo/VeloTimer/commit/a234f13c90d73c77d6710631cf38944885114a4e))

<a name="2.1.0-alpha.49"></a>
## [2.1.0-alpha.49](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.49) (2026-11-27)

### Bug Fixes

* **webui:** reject protocol-relative login return URLs ([#135](https://www.github.com/asbjorjo/VeloTimer/issues/135)) ([556a008](https://www.github.com/asbjorjo/VeloTimer/commit/556a00895c958bc350f913b054a65e4d84c5c331))

<a name="2.1.0-alpha.48"></a>
## [2.1.0-alpha.48](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.48) (2026-11-27)

### Bug Fixes

* **ci:** repair Charts CI and Development Release on v2 ([#134](https://www.github.com/asbjorjo/VeloTimer/issues/134)) ([4efebce](https://www.github.com/asbjorjo/VeloTimer/commit/4efebcefe919877633c293351de56ef7f7ccc4e1))

<a name="2.1.0-alpha.47"></a>
## [2.1.0-alpha.47](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.47) (2026-11-20)

### Features

* **statistics:** preload hall of fame categories ([#131](https://www.github.com/asbjorjo/VeloTimer/issues/131)) ([327237b](https://www.github.com/asbjorjo/VeloTimer/commit/327237ba33e12b126213a33d31bd89cfff702ecb))

<a name="2.1.0-alpha.46"></a>
## [2.1.0-alpha.46](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.46) (2026-11-18)

### Features

* **statistics:** support facility-specific lap distances ([#130](https://www.github.com/asbjorjo/VeloTimer/issues/130)) ([a0a56d5](https://www.github.com/asbjorjo/VeloTimer/commit/a0a56d52e7bc7e11cb93f7d43e1ef6b3788f5b27))

<a name="2.1.0-alpha.45"></a>
## [2.1.0-alpha.45](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.45) (2026-11-18)

### Features

* **webui:** show application version on about page ([2ec17f8](https://www.github.com/asbjorjo/VeloTimer/commit/2ec17f8cd33de642edc738b54a01cb254f31208b))

<a name="2.1.0-alpha.44"></a>
## [2.1.0-alpha.44](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.44) (2026-11-18)

### Bug Fixes

* force rebuild ([9d032f1](https://www.github.com/asbjorjo/VeloTimer/commit/9d032f1ad1a48e31308464ae8f538a4244cc305c))

<a name="2.1.0-alpha.43"></a>

## [2.1.0-alpha.43](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.43) (2026-11-17)

### Bug Fixes

* **statistics:** undo hof query changes ([67318e7](https://www.github.com/asbjorjo/VeloTimer/commit/67318e76591a877782bfd699b9e872591a6a52d7))

<a name="2.1.0-alpha.42"></a>

## [2.1.0-alpha.42](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.42) (2026-11-17)

### Bug Fixes

* **statistics:** sorting direction for hof query ([1598daa](https://www.github.com/asbjorjo/VeloTimer/commit/1598daab858ebefb836682382233f420cb59c8c6))

<a name="2.1.0-alpha.41"></a>

## [2.1.0-alpha.41](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.41) (2026-11-17)

### Bug Fixes

* **statistics:** Simplify HOF query ([0ec2ffe](https://www.github.com/asbjorjo/VeloTimer/commit/0ec2ffecc4efd95f52a47f6d847563adc8e1792e))

<a name="2.1.0-alpha.40"></a>

## [2.1.0-alpha.40](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.40) (2026-11-17)

### Bug Fixes

* **statistics:** get hall of fame using group by ([694c2fc](https://www.github.com/asbjorjo/VeloTimer/commit/694c2fceea0f49cb1cc4687933b874c361d6aec6))

<a name="2.1.0-alpha.39"></a>

## [2.1.0-alpha.39](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.39) (2026-11-17)

### Features

* **statistics:** show entry contributions inline ([#128](https://www.github.com/asbjorjo/VeloTimer/issues/128)) ([cf75969](https://www.github.com/asbjorjo/VeloTimer/commit/cf75969b0ffd786e34a902d838af2bc57e4660d6))

<a name="2.1.0-alpha.38"></a>

## [2.1.0-alpha.38](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.38) (2026-11-17)

### Features

* **statistics:** filter and sort admin entries from table headers ([#127](https://www.github.com/asbjorjo/VeloTimer/issues/127)) ([91e5417](https://www.github.com/asbjorjo/VeloTimer/commit/91e5417d270911db50b3b163bf069c4cce4f473f))

<a name="2.1.0-alpha.37"></a>

## [2.1.0-alpha.37](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.37) (2026-11-17)

### Features

* **statistics:** add admin controls for invalid statistics entries ([#126](https://www.github.com/asbjorjo/VeloTimer/issues/126)) ([7914aac](https://www.github.com/asbjorjo/VeloTimer/commit/7914aac5ee2175d758d03571dfa17e27619dce09))

<a name="2.1.0-alpha.36"></a>

## [2.1.0-alpha.36](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.36) (2026-11-17)

### Bug Fixes

* **statistics:** add required intermediate statistics points ([#125](https://www.github.com/asbjorjo/VeloTimer/issues/125)) ([c0f20a3](https://www.github.com/asbjorjo/VeloTimer/commit/c0f20a3a982cdd53c0f413b1377b2ab2ff8949c6))

<a name="2.1.0-alpha.35"></a>

## [2.1.0-alpha.35](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.35) (2026-11-06)

### Bug Fixes

* **notifications:** import the published browser module from app root ([46e8dc0](https://www.github.com/asbjorjo/VeloTimer/commit/46e8dc07c84f3b359f77c6758b9775fe15f45374))

<a name="2.1.0-alpha.34"></a>

## [2.1.0-alpha.34](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.34) (2026-11-06)

### Features

* **notifications:** add realtime snackbars and scoped dismissals ([#124](https://www.github.com/asbjorjo/VeloTimer/issues/124)) ([25bcd57](https://www.github.com/asbjorjo/VeloTimer/commit/25bcd5749236320aa668e0c95db79042fd317e05))

### Bug Fixes

* Do not publish test projects ([3590a95](https://www.github.com/asbjorjo/VeloTimer/commit/3590a95f9c9ae3c5caf52b7432cecf16bb75d350))

<a name="2.1.0-alpha.33"></a>

## [2.1.0-alpha.33](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.33) (2026-11-05)

### Bug Fixes

* **statistics:** statistics start lookup for multi-segment items ([#123](https://www.github.com/asbjorjo/VeloTimer/issues/123)) ([4eb71c2](https://www.github.com/asbjorjo/VeloTimer/commit/4eb71c21f102080006c3ce2294cd74d1d281890d))

<a name="2.1.0-alpha.32"></a>

## [2.1.0-alpha.32](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.32) (2026-11-05)

### Bug Fixes

* **webui:** deduplicate hall of fame selection requests ([223d936](https://www.github.com/asbjorjo/VeloTimer/commit/223d9368ddc3d3c131c49e938db74505596a8dfc))
* **webui:** omit null facility from hall of fame URLs ([06b29af](https://www.github.com/asbjorjo/VeloTimer/commit/06b29af4001b9d3359b0ae2e1a3a779a4595d567))

<a name="2.1.0-alpha.31"></a>

## [2.1.0-alpha.31](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.31) (2026-11-05)

### Features

* **statistics:** add basic tabbed hall of fame ([#122](https://www.github.com/asbjorjo/VeloTimer/issues/122)) ([77dfa70](https://www.github.com/asbjorjo/VeloTimer/commit/77dfa700161cf2d908c7a25bcffad14c1478aec0))

<a name="2.1.0-alpha.30"></a>

## [2.1.0-alpha.30](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.30) (2026-11-05)

### Features

* **messagebus:** deploy Service Bus topology via Helm pre-install/upgrade hook ([#121](https://www.github.com/asbjorjo/VeloTimer/issues/121)) ([f8538e1](https://www.github.com/asbjorjo/VeloTimer/commit/f8538e1609390c3f1a4880a50113a039c10a9337))

<a name="2.1.0-alpha.29"></a>

## [2.1.0-alpha.29](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.29) (2026-11-04)

### Bug Fixes

* Add subscription filters ([717d554](https://www.github.com/asbjorjo/VeloTimer/commit/717d554ba623fdbfb1477d38c20d9892e1cce214))

<a name="2.1.0-alpha.28"></a>

## [2.1.0-alpha.28](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.28) (2026-11-04)

### Bug Fixes

* Enable provisioning for agent ([64f5fcf](https://www.github.com/asbjorjo/VeloTimer/commit/64f5fcfa8a4418757db4e80e2bf784950a89a07a))
* Enable topology provisioning for all modules ([d89f741](https://www.github.com/asbjorjo/VeloTimer/commit/d89f7412bb13a7d8ab9245d8d33b49e1e1a98de2))
* Remove -test suffix from messaging topics ([f07379e](https://www.github.com/asbjorjo/VeloTimer/commit/f07379e0d41cb63a6afc2098d87db9a2f880f4fb))

<a name="2.1.0-alpha.27"></a>

## [2.1.0-alpha.27](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.27) (2026-11-04)

### Features

* **statistics:** add statistics approval thresholds and historical revalidation ([#118](https://www.github.com/asbjorjo/VeloTimer/issues/118)) ([8b55110](https://www.github.com/asbjorjo/VeloTimer/commit/8b551103f5957a239c4194763f01ec93fc602eeb))

<a name="2.1.0-alpha.26"></a>

## [2.1.0-alpha.26](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.26) (2026-11-02)

### Features

* add time-bound timing associations and event-time resolution ([#117](https://www.github.com/asbjorjo/VeloTimer/issues/117)) ([77a0425](https://www.github.com/asbjorjo/VeloTimer/commit/77a042506fe7f40efef4c1f8bb37f5fd86e2fc7f))

<a name="2.1.0-alpha.25"></a>

## [2.1.0-alpha.25](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.25) (2026-11-02)

### Bug Fixes

* reset agent version ([c3b7938](https://www.github.com/asbjorjo/VeloTimer/commit/c3b7938b2e613c53effc4d080bc8c3604fc4237e))
* **agent:** make agent messaging resilient to Service Bus outages ([#116](https://www.github.com/asbjorjo/VeloTimer/issues/116)) ([5cc9b00](https://www.github.com/asbjorjo/VeloTimer/commit/5cc9b000c844b7383a6fcbfadc92ae19d8cc56eb))

<a name="2.1.0-alpha.24"></a>

## [2.1.0-alpha.24](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.24) (2026-11-02)

### Bug Fixes

* **webui:** follow selected language for date and time formatting ([#115](https://www.github.com/asbjorjo/VeloTimer/issues/115)) ([d48eafe](https://www.github.com/asbjorjo/VeloTimer/commit/d48eafe2907c77650f3fdd01e342158312738533))

<a name="2.1.0-alpha.23"></a>

## [2.1.0-alpha.23](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.23) (2026-11-01)

### Features

* **passing-migration:** add the plan ([f8c4b77](https://www.github.com/asbjorjo/VeloTimer/commit/f8c4b77925053b2844a97cfafa29dee778c38354))

<a name="2.1.0-alpha.22"></a>

## [2.1.0-alpha.22](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.22) (2026-10-31)

### Features

* **cache:** add phase-three versioned module caching ([#113](https://www.github.com/asbjorjo/VeloTimer/issues/113)) ([829b5cd](https://www.github.com/asbjorjo/VeloTimer/commit/829b5cd2abd52619789723713734680691b31c71))

<a name="2.1.0-alpha.21"></a>

## [2.1.0-alpha.21](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.21) (2026-10-31)

### Bug Fixes

* **webui:** merge login issuer correction into v2 ([f613190](https://www.github.com/asbjorjo/VeloTimer/commit/f613190d7574a83e8a5e79b46c463cbda365c58f))
* **webui:** preserve validated issuer in login tickets ([936b0cb](https://www.github.com/asbjorjo/VeloTimer/commit/936b0cbbdf7724294e661d8cb4e7a78d0578f91f))

<a name="2.1.0-alpha.20"></a>

## [2.1.0-alpha.20](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.20) (2026-10-31)

### Bug Fixes

* **webui:** cache preferences and isolate lookup snapshots ([175bf7e](https://www.github.com/asbjorjo/VeloTimer/commit/175bf7e3a3df80d31aadc84717ba496b66dae705))
* **webui:** merge isolated UI caching into v2 ([b796c42](https://www.github.com/asbjorjo/VeloTimer/commit/b796c423ff8b1d0d14ee3d39551791766695ad50))

<a name="2.1.0-alpha.19"></a>

## [2.1.0-alpha.19](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.19) (2026-10-31)

### Bug Fixes

* **cache:** merge backend cache corrections into v2 ([3939625](https://www.github.com/asbjorjo/VeloTimer/commit/393962576c560d365b80af9986ca7beba7c710d4))
* **cache:** unify backend invalidation and correct cache behavior ([1e83754](https://www.github.com/asbjorjo/VeloTimer/commit/1e83754f2188c62a2507c06c27725156b0d4bb89))

<a name="2.1.0-alpha.18"></a>

## [2.1.0-alpha.18](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.18) (2026-10-31)

### Bug Fixes

* **webui:** derive public statistics selection from the URI ([8aaee9a](https://www.github.com/asbjorjo/VeloTimer/commit/8aaee9ad851b40b7e845d65cc2dee6a8f5cf05e3))

<a name="2.1.0-alpha.17"></a>

## [2.1.0-alpha.17](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.17) (2026-10-31)

### Features

* **preferences:** add user units and time display settings ([#112](https://www.github.com/asbjorjo/VeloTimer/issues/112)) ([a08ed9e](https://www.github.com/asbjorjo/VeloTimer/commit/a08ed9e8dee1cc1335b4fc04f083131e541184a6))

<a name="2.1.0-alpha.16"></a>

## [2.1.0-alpha.16](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.16) (2026-10-31)

### Bug Fixes

* **chart:** add facilities API service mapping to stats ([2c43b90](https://www.github.com/asbjorjo/VeloTimer/commit/2c43b90e204b7f27877214aaebd43f4890f7014f))

<a name="2.1.0-alpha.15"></a>

## [2.1.0-alpha.15](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.15) (2026-10-31)

### Features

* **statistics:** add public filtered statistics views ([#111](https://www.github.com/asbjorjo/VeloTimer/issues/111)) ([60add28](https://www.github.com/asbjorjo/VeloTimer/commit/60add2823e1a7b1246e6ba9ba14d4f142cb4f7b8))

<a name="2.1.0-alpha.14"></a>

## [2.1.0-alpha.14](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.14) (2026-10-31)

### Bug Fixes

* **ui:** remove login item from side menu ([0446357](https://www.github.com/asbjorjo/VeloTimer/commit/0446357777845b41a2a8aa4602149733085ca2de))

<a name="2.1.0-alpha.13"></a>

## [2.1.0-alpha.13](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.13) (2026-10-31)

### Bug Fixes

* **users-migration:** normalize rider names before creating Keycloak users ([824130d](https://www.github.com/asbjorjo/VeloTimer/commit/824130d368b13e0f7fbfb6f783b92a17dcd13bd0))

<a name="2.1.0-alpha.12"></a>

## [2.1.0-alpha.12](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.12) (2026-10-30)

### Bug Fixes

* **users-migration:** log and skip riders whose identity lookup fails ([2779a45](https://www.github.com/asbjorjo/VeloTimer/commit/2779a458ee4e5f1cf77532319efb33d23116d281))

<a name="2.1.0-alpha.11"></a>

## [2.1.0-alpha.11](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.11) (2026-10-30)

### Bug Fixes

* **users-migration:** make ownership and profile migration retry-safe ([2081b32](https://www.github.com/asbjorjo/VeloTimer/commit/2081b3207e9566bef03bb0287f7109ffdf922cbb))

<a name="2.1.0-alpha.10"></a>

## [2.1.0-alpha.10](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.10) (2026-10-30)

### Features

* **charts:** run schema migrations as release hooks ([b7c027c](https://www.github.com/asbjorjo/VeloTimer/commit/b7c027c801dfe1fb3d6c6a5a3523651571343d56))

<a name="2.1.0-alpha.9"></a>

## [2.1.0-alpha.9](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.9) (2026-10-30)

### Features

* **webui:** localize data grid pager ([6f832a5](https://www.github.com/asbjorjo/VeloTimer/commit/6f832a51b37b610f3e89c3e4d7827d8f6d7f9903))

<a name="2.1.0-alpha.8"></a>

## [2.1.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.8) (2026-10-30)

### Features

* **webui:** improve app bar profile and language controls ([4a183b8](https://www.github.com/asbjorjo/VeloTimer/commit/4a183b82cb5d81db8ff3a7bc6be30e7f52dde17f))
* **webui:** move auth actions to top bar ([832bd1f](https://www.github.com/asbjorjo/VeloTimer/commit/832bd1f4ec757f44decee3266cd6a1e55bf4c54f))

<a name="2.1.0-alpha.7"></a>

## [2.1.0-alpha.7](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.7) (2026-10-30)

### Features

* frontend localization and Profiles preferences ([#110](https://www.github.com/asbjorjo/VeloTimer/issues/110)) ([a5a80f1](https://www.github.com/asbjorjo/VeloTimer/commit/a5a80f14b04af4077b8bce7444b4254ff6e217bb))

<a name="2.1.0-alpha.6"></a>

## [2.1.0-alpha.6](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.6) (2026-10-30)

### Features

* **transponders:** use server-side MudDataGrid ([1ea4a81](https://www.github.com/asbjorjo/VeloTimer/commit/1ea4a813cab24872ed4b3c7380f429d66da00321))

<a name="2.1.0-alpha.5"></a>

## [2.1.0-alpha.5](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.5) (2026-10-30)

### Features

* **transponders:** add column filtering and sorting ([03eb8df](https://www.github.com/asbjorjo/VeloTimer/commit/03eb8dfe5ac858df014e3897a2759e772a169308))

<a name="2.1.0-alpha.4"></a>

## [2.1.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.4) (2026-10-30)

### Features

* **transponders:** add ownership-scoped status pages ([74b2cb8](https://www.github.com/asbjorjo/VeloTimer/commit/74b2cb80e1be135fa68a6db8ddd19674a51e60cc))

<a name="2.1.0-alpha.3"></a>

## [2.1.0-alpha.3](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.3) (2026-10-29)

### Bug Fixes

* Use correct method to get facility ([a83e22d](https://www.github.com/asbjorjo/VeloTimer/commit/a83e22d4bc719a0a2e733581fa69d8e5c3ce6452))

<a name="2.1.0-alpha.2"></a>

## [2.1.0-alpha.2](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.2) (2026-10-29)

### Features

* **statistics:** reconcile profiles on ownership changes ([5043e48](https://www.github.com/asbjorjo/VeloTimer/commit/5043e48a6ba3c002bafbdd124216fba1dbbed672))
* **timing:** emit ownership changes through transactional outbox ([bbd48c8](https://www.github.com/asbjorjo/VeloTimer/commit/bbd48c8736f70073848e838faba3a9708f694d7f))

<a name="2.1.0-alpha.1"></a>

## [2.1.0-alpha.1](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.1) (2026-10-29)

### Features

* **timing:** expose transponder last-seen timestamps ([b20e9c1](https://www.github.com/asbjorjo/VeloTimer/commit/b20e9c1c6a298e2b9aa1c8de60e3167a2ddc524e))
* **timing:** paginate transponder management server-side ([ee1e721](https://www.github.com/asbjorjo/VeloTimer/commit/ee1e72127e9c2d0a9ec967a475a2e92aab4dd985))
* **web:** show transponder last seen in administration ([303e73f](https://www.github.com/asbjorjo/VeloTimer/commit/303e73fa52bb7bfe6df9efadc883538f9aaba3ae))

<a name="2.1.0-alpha.0"></a>

## [2.1.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v2.1.0-alpha.0) (2026-10-29)

### Features

* Add authentication to modules ([89b9df6](https://www.github.com/asbjorjo/VeloTimer/commit/89b9df66b7d9f1bb5ab2a012e03a728ebea1cc7d))
* Add client for keycloak account API ([9525e8f](https://www.github.com/asbjorjo/VeloTimer/commit/9525e8ff1b4214b67a6949537af290d297371b48))
* Allow unlinking providers ([ae38565](https://www.github.com/asbjorjo/VeloTimer/commit/ae38565f05a36240904b3e42b7aa557daff130da))
* Auto-generate all clients on build ([c889c91](https://www.github.com/asbjorjo/VeloTimer/commit/c889c91501b3687031ac7a9497f3aa9f02de11e6))
* Auto-generate API client ([abcd444](https://www.github.com/asbjorjo/VeloTimer/commit/abcd44443f08e573241b614e2ec1371a0c2c76e8))
* Extend token expiration duration to 7 days ([22b47e4](https://www.github.com/asbjorjo/VeloTimer/commit/22b47e4c8617e0a344caac1e25a58c8abf558257))
* Generate OpenAPI specs at build ([d9cf32f](https://www.github.com/asbjorjo/VeloTimer/commit/d9cf32ff293a0d444385f190384e7774361770d1))
* Pass kc_action for application initiated actions ([6374fc2](https://www.github.com/asbjorjo/VeloTimer/commit/6374fc275448f2ddff5e5f4d14c5314a8761a56e))
* Try to add link for social providers on account ([8adda6a](https://www.github.com/asbjorjo/VeloTimer/commit/8adda6a79da004b5c3f239fecde049d411f8f80a))
* User Duende library for token handling ([c1f070e](https://www.github.com/asbjorjo/VeloTimer/commit/c1f070e5e42ed2e221eca49698980ed77450ce34))

### Bug Fixes

* Add azure messaging traces ([7ee0d16](https://www.github.com/asbjorjo/VeloTimer/commit/7ee0d1655ed96747cac6a8f7ae3e8512dd1f199c))
* Add DNS SRV service discovery ([1f86abe](https://www.github.com/asbjorjo/VeloTimer/commit/1f86abef685f5c8e68a4d7040d70ee0e7c56a822))
* Add explicit filter for otel loggin ([81ab2c4](https://www.github.com/asbjorjo/VeloTimer/commit/81ab2c482732de1a2f6b398742da8eef68499b33))
* Add forwarded headers from gateway ([bca0b8c](https://www.github.com/asbjorjo/VeloTimer/commit/bca0b8c6e6a3a5efe0578eda76cc11312e139485))
* Add generated API spec ([118e869](https://www.github.com/asbjorjo/VeloTimer/commit/118e8698fc3a671d6e1b2dc75c8f7f054a6e1a23))
* Add keycloak reference to services in apphost ([b5290e9](https://www.github.com/asbjorjo/VeloTimer/commit/b5290e94ad76153d6d77ce53820eca1557d92b96))
* Add logging to otlp ([c5dd92d](https://www.github.com/asbjorjo/VeloTimer/commit/c5dd92da5a67773cec861034ecc5452a78c7118d))
* Add package repository ([4f8a17f](https://www.github.com/asbjorjo/VeloTimer/commit/4f8a17fe30361335c1681640045f8162615ba860))
* Add suffic for dns srv service discovery ([ff15a1b](https://www.github.com/asbjorjo/VeloTimer/commit/ff15a1b147f1b4f6620b318def28259653068679))
* Add version to project ([fef4eab](https://www.github.com/asbjorjo/VeloTimer/commit/fef4eab2902c0337cc23f43d1bebfa0a1f086eef))
* Align package versions ([10d9694](https://www.github.com/asbjorjo/VeloTimer/commit/10d969425c845f4eaf04501982123edb2876a367))
* Align versions ([bec037f](https://www.github.com/asbjorjo/VeloTimer/commit/bec037f08f61d36179f77aa3f343d2ea7a5f8271))
* Apply https to development ([4c01816](https://www.github.com/asbjorjo/VeloTimer/commit/4c01816a3d06fd966bb2d089130c08f3ff12f542))
* Bump version ([dde23fb](https://www.github.com/asbjorjo/VeloTimer/commit/dde23fb9cb172ed264f11c8c30f46869147e08c4))
* Conflict ([98c3834](https://www.github.com/asbjorjo/VeloTimer/commit/98c383488aee3c230ac74352ffa73874729fe87c))
* Conflict ([f953577](https://www.github.com/asbjorjo/VeloTimer/commit/f95357761015e9dde5f8d636eef6cff77e9bba1b))
* Container image and do not build test as container ([c5b86a8](https://www.github.com/asbjorjo/VeloTimer/commit/c5b86a8a1b0c3a86f6c1ec48cabaf373c95fbe84))
* Correct URL for login/out ([e6ca92e](https://www.github.com/asbjorjo/VeloTimer/commit/e6ca92efb197962bb0456fdeb3beae8b74822b8e))
* Desperate times ([786b688](https://www.github.com/asbjorjo/VeloTimer/commit/786b6882ef8a2ccffe8365ad0b4e8c0972d4ba3e))
* Do not call addopentelemetry to register meters and sources ([c1f82d0](https://www.github.com/asbjorjo/VeloTimer/commit/c1f82d0d168bb69e56a28e7bec2b3c5de379f57e))
* Do not include API assets in client ([9239a0f](https://www.github.com/asbjorjo/VeloTimer/commit/9239a0f27f2e67717af72c50beea09099222e142))
* Do not use --include-symbols ([3450426](https://www.github.com/asbjorjo/VeloTimer/commit/3450426463e3b6aaf95bac5f2b922a1f486b7475))
* Drop ContainerRegistry from publish command ([e2c55f9](https://www.github.com/asbjorjo/VeloTimer/commit/e2c55f94ad21df4d8e1c96e65faeeaaebb37b138))
* Enable all sorts of endpoint resulotion ([cbd4e72](https://www.github.com/asbjorjo/VeloTimer/commit/cbd4e72dc422836afcb19346703822efd173994d))
* Force build ([2724ff7](https://www.github.com/asbjorjo/VeloTimer/commit/2724ff711d251cfd475dde4d0f3419ea787e918c))
* Force build ([017efe6](https://www.github.com/asbjorjo/VeloTimer/commit/017efe6f6b72485b98ce47b1d2917f24c76623be))
* Interceptor can go when instrumenting servicebus ([23e86d5](https://www.github.com/asbjorjo/VeloTimer/commit/23e86d5343cc234ce939d05aecbd0179c8d6e87f))
* Just force scheme to https ([d2b044b](https://www.github.com/asbjorjo/VeloTimer/commit/d2b044b2f1571d37b8bff0ae67588f09f5f6ab67))
* Just go back to defaults ([8d61cb7](https://www.github.com/asbjorjo/VeloTimer/commit/8d61cb7c1a6ad9aca8d87e923c95f48fda7c5006))
* Just use OpenAPI project reference.... ([b6e6189](https://www.github.com/asbjorjo/VeloTimer/commit/b6e6189bb82f7fb951fc716afcd8591c93cc31cf))
* Mockup some UI things ([c21346c](https://www.github.com/asbjorjo/VeloTimer/commit/c21346ca14981c9ae2e11a81f7fc4892469e9857))
* Move migration history to ef schema ([db3e856](https://www.github.com/asbjorjo/VeloTimer/commit/db3e856ba87f90c1d018e1639aad6911aca19141))
* Prefix service name with velotime ([82f87b9](https://www.github.com/asbjorjo/VeloTimer/commit/82f87b918ee44f8b82f96318c164affd7ceddbbd))
* Re-run migrations ([9ec6bf7](https://www.github.com/asbjorjo/VeloTimer/commit/9ec6bf74298e1c042bf62555b00ed15e64233f28))
* Remove adding otel exporter to logging ([3536d3b](https://www.github.com/asbjorjo/VeloTimer/commit/3536d3b23cd30d3e78c843fa45ce131f304664da))
* Remove DNS SRV service discovery ([a5788ff](https://www.github.com/asbjorjo/VeloTimer/commit/a5788ff47003cd18324c48942e34eb40553192e9))
* Remove explicit filter for otel logs ([26955df](https://www.github.com/asbjorjo/VeloTimer/commit/26955dfe23d5bb87b6d412faed31ae55018486f5))
* Remove unused import ([ed273af](https://www.github.com/asbjorjo/VeloTimer/commit/ed273aff6e4ee6cc3d8cda8797bb957805998b48))
* Required for something ([7c0812d](https://www.github.com/asbjorjo/VeloTimer/commit/7c0812dc43da5a6bbaceb63c8d9f145409fca37c))
* Required for something ([d2ccb94](https://www.github.com/asbjorjo/VeloTimer/commit/d2ccb94b375db59b9ef40d1128b9f3512aed8fd3))
* See if publish runs ([5fb53e4](https://www.github.com/asbjorjo/VeloTimer/commit/5fb53e4369ce331a999d5931580d20e677a616f1))
* Send token with API requests ([a832b05](https://www.github.com/asbjorjo/VeloTimer/commit/a832b0557c339cd8416c731d33932656b758d383))
* Set authority explicitly outside development ([7e2acfc](https://www.github.com/asbjorjo/VeloTimer/commit/7e2acfc01a3714c2fd63f4867977a5aaa833f328))
* Set container image names ([88b9803](https://www.github.com/asbjorjo/VeloTimer/commit/88b9803c570167f8b75f6ff9d47e9675f5f29988))
* Switch all to aspnet base image ([cf9b6da](https://www.github.com/asbjorjo/VeloTimer/commit/cf9b6da3b7f573965c113327ea4babc9ed198f83))
* Tag all images with version ([b223691](https://www.github.com/asbjorjo/VeloTimer/commit/b22369105bd1fbb1d9f2e6bd23d70042326b1492))
* Token endpoint ([510aa67](https://www.github.com/asbjorjo/VeloTimer/commit/510aa67bae7158e0b013e0037df88aa8e4460b7b))
* Try explicit config of log export ([369bd1d](https://www.github.com/asbjorjo/VeloTimer/commit/369bd1d99de22dd8725b19bc125c5335db5d7993))
* Try to change order of otel registrations ([0ca8c25](https://www.github.com/asbjorjo/VeloTimer/commit/0ca8c253367af2941f4e6bec07bb827660f708b8))
* Update container base image to use alpine variant ([22d19cb](https://www.github.com/asbjorjo/VeloTimer/commit/22d19cbf98722e26e7cc567fcacf1fe08392856d))
* Update container base image to use alpine variant ([e37d678](https://www.github.com/asbjorjo/VeloTimer/commit/e37d6784c709d55d8e31194eb72157ab42e1378b))
* Update project file for container configuration ([9589900](https://www.github.com/asbjorjo/VeloTimer/commit/9589900a276a9929d7736d6e6de2527cb9f270c6))
* Update project file for container settings and globalization ([ba2c5a4](https://www.github.com/asbjorjo/VeloTimer/commit/ba2c5a4569913873467a324062e2acef706a7b9a))
* Use duende things, not keycloak ([6e4aef7](https://www.github.com/asbjorjo/VeloTimer/commit/6e4aef781533e0eba7c3fc4103671dcc12fc3075))
* Use http for internal services ([fe1854c](https://www.github.com/asbjorjo/VeloTimer/commit/fe1854cd62acc338daf69faefb5d3a4721ed60ef))
* Use snake case at runtime ([a15c2d1](https://www.github.com/asbjorjo/VeloTimer/commit/a15c2d1413b1f2a2ff063de53d1b64622c7ef7c8))
* Where to push images ([2701ebe](https://www.github.com/asbjorjo/VeloTimer/commit/2701ebe24c94b297451e9bbd5e478d30b44bcb65))
* Wrong case in filename ([06cccf3](https://www.github.com/asbjorjo/VeloTimer/commit/06cccf33539b110350b3ab6697c3ca9315936ed6))

<a name="3.0.0-alpha.75"></a>

## [3.0.0-alpha.75](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.75) (2026-10-29)

### Bug Fixes

* **statistics:** authorize profile writes with admin permissions ([cb6caa3](https://www.github.com/asbjorjo/VeloTimer/commit/cb6caa3ec7b320d4ac609b6bda779f99b652a56f))

<a name="3.0.0-alpha.74"></a>

## [3.0.0-alpha.74](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.74) (2026-10-29)

### Features

* **statistics:** add public best-results query ([195fa7d](https://www.github.com/asbjorjo/VeloTimer/commit/195fa7d303655c2d76da7690e9310ad3fd624dbb))
* **web:** display reusable best-times table on home page ([d590fdd](https://www.github.com/asbjorjo/VeloTimer/commit/d590fddf010ced974d596fca5426f7ee104adc3f))
* **web:** expose best results through statistics services ([3e0208f](https://www.github.com/asbjorjo/VeloTimer/commit/3e0208f180dcc3a277887a52b9adec379f05d170))

### Bug Fixes

* **helm:** configure migration API service discovery ([faecd5a](https://www.github.com/asbjorjo/VeloTimer/commit/faecd5ac321d6eb32e25b81ec06bf22209425db3))

<a name="3.0.0-alpha.73"></a>

## [3.0.0-alpha.73](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.73) (2026-10-29)

### Bug Fixes

* **timing:** declare no-content mutation responses in OpenAPI ([5fc1b9f](https://www.github.com/asbjorjo/VeloTimer/commit/5fc1b9f1021b7b906fcf03c4045168a79d8e2296))
* **web:** accept all 2xx statuses for no-body upstream mutations ([8636b11](https://www.github.com/asbjorjo/VeloTimer/commit/8636b1124cb9ec43bb436c6aba1b70be1d38daf9))

<a name="3.0.0-alpha.72"></a>

## [3.0.0-alpha.72](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.72) (2026-10-29)

### Features

* **helm:** add global OIDC authority configuration ([7bb5c0a](https://www.github.com/asbjorjo/VeloTimer/commit/7bb5c0a168fa46bc756739ba3190a92e900aa937))
* **statistics:** add scoped transponder owner profile lookups ([6640136](https://www.github.com/asbjorjo/VeloTimer/commit/664013651ed1b7d1fee88f5953af95e60bac339c))
* **timing:** support dated transponder ownership registration ([55ce5f6](https://www.github.com/asbjorjo/VeloTimer/commit/55ce5f6fefde3df8fa28b75fd799dcb874e51f46))
* **web:** add local registration dates to transponder forms ([9b05a8e](https://www.github.com/asbjorjo/VeloTimer/commit/9b05a8e40a2999537c91aca66c0b228db6fd3574))
* **web:** forward dated registration and ownership confirmation ([f43dd6a](https://www.github.com/asbjorjo/VeloTimer/commit/f43dd6a13cdaace0ca3a9104773f31ba6d1e0319))
* **web:** resolve transponder owners through a read-only directory ([5b6bb8c](https://www.github.com/asbjorjo/VeloTimer/commit/5b6bb8c041c4e6fad36d92f2d1c9a0f387d5ae4f))
* **web:** show named transponder owners and searchable selection ([fb0c89e](https://www.github.com/asbjorjo/VeloTimer/commit/fb0c89edfc18dc26f811a9a8b67ee605e472ac69))

### Bug Fixes

* Update role mapping and default role ([0a295f4](https://www.github.com/asbjorjo/VeloTimer/commit/0a295f49b5f34d14700e392b89ac342ffec3fce2))

<a name="3.0.0-alpha.71"></a>

## [3.0.0-alpha.71](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.71) (2026-10-27)

### Features

* Stop requesting velotime scope ([49bb46b](https://www.github.com/asbjorjo/VeloTimer/commit/49bb46b629b4ffa897bf755e3d54ec413be67b2b))

<a name="3.0.0-alpha.70"></a>

## [3.0.0-alpha.70](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.70) (2026-10-27)

### Bug Fixes

* **telemetry:** avoid OTLP exporter conflicts with auto instrumentation ([80b68cb](https://www.github.com/asbjorjo/VeloTimer/commit/80b68cb0c3d8316b7160ab91214e78aa9d598e1a))

<a name="3.0.0-alpha.69"></a>

## [3.0.0-alpha.69](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.69) (2026-10-26)

### Bug Fixes

* Do not required OIDC AUDIENCE when building API spec ([102c46a](https://www.github.com/asbjorjo/VeloTimer/commit/102c46af7bea98f5679d1122aa3e7e0cd22cb3c2))
* Remove unused link call ([54066ea](https://www.github.com/asbjorjo/VeloTimer/commit/54066ea0d387213c2eb64629065997fc3bd937b1))

<a name="3.0.0-alpha.68"></a>

## [3.0.0-alpha.68](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.68) (2026-10-26)

### Features

* **charts:** support OIDC_AUDIENCE configuration for module api charts ([d464889](https://www.github.com/asbjorjo/VeloTimer/commit/d464889894d870eb147800908a4285df69f457d9))

### Bug Fixes

* **chart:** Fix line breaks ([4542380](https://www.github.com/asbjorjo/VeloTimer/commit/4542380c66c3589627b9b8205ae874a9e15ffdb0))

<a name="3.0.0-alpha.67"></a>

## [3.0.0-alpha.67](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.67) (2026-10-26)

### Features

* Application helm chart ([6429009](https://www.github.com/asbjorjo/VeloTimer/commit/64290095d3386be6298e6c992abc87cde079d150))
* **auth:** configure OIDC audience using application base URL ([963c459](https://www.github.com/asbjorjo/VeloTimer/commit/963c459e3b776b4d6fc8b25d4b978db182f001e1))

<a name="3.0.0-alpha.66"></a>

## [3.0.0-alpha.66](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.66) (2026-10-26)

### Features

* **webui:** add development-only auth debug page ([d6b03be](https://www.github.com/asbjorjo/VeloTimer/commit/d6b03be488bc8b9c18dc536ef087589157788554))

<a name="3.0.0-alpha.65"></a>

## [3.0.0-alpha.65](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.65) (2026-10-25)

### Features

* **auth:** authorize administration with permission claims ([adc19bf](https://www.github.com/asbjorjo/VeloTimer/commit/adc19bf335acef8bfdbeff77ead63272afbda334))
* **facilities:** manage facilities and course layouts ([d7974c7](https://www.github.com/asbjorjo/VeloTimer/commit/d7974c73764c87cdd45628be3527a2241d791086))
* **statistics:** manage items and configurations ([1c3f509](https://www.github.com/asbjorjo/VeloTimer/commit/1c3f509b2322d1794db3fdc91e4731c41394f178))
* **timing:** manage installations and transponder ownership ([f9f5d06](https://www.github.com/asbjorjo/VeloTimer/commit/f9f5d06ea71e80ea5ac814e82e4dca1bf587848f))
* **webui:** replace administration pages with policy-driven workflows ([d0e7c39](https://www.github.com/asbjorjo/VeloTimer/commit/d0e7c39a5d87d7d1d80c8d6ac9999300367e4667))

### Bug Fixes

* **auth:** map Keycloak realm roles from UserInfo ([09c86cc](https://www.github.com/asbjorjo/VeloTimer/commit/09c86cce80d030c1fc9804c5f0393e30d36479fb))

<a name="3.0.0-alpha.64"></a>

## [3.0.0-alpha.64](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.64) (2026-10-23)

### Features

* **webui:** share data protection keys and auth state across replicas ([7f12cd5](https://www.github.com/asbjorjo/VeloTimer/commit/7f12cd591fcde12f17ac8f8112dace6de0c346f2))

<a name="3.0.0-alpha.63"></a>

## [3.0.0-alpha.63](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.63) (2026-10-23)

### Features

* **webui:** implement backend-for-frontend pattern ([b5f4226](https://www.github.com/asbjorjo/VeloTimer/commit/b5f42266689d69ff29a193a01585686b64cf5d89))

### Bug Fixes

* webui client should not be published by itself ([b17f6b3](https://www.github.com/asbjorjo/VeloTimer/commit/b17f6b352348589ffc1f913c0a62c79b6a42136e))

<a name="3.0.0-alpha.62"></a>

## [3.0.0-alpha.62](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.62) (2026-10-19)

### Features

* Add basic devcontainer support ([ced957f](https://www.github.com/asbjorjo/VeloTimer/commit/ced957f50bdc888bb14690ef407eff7dd6a941bf))
* **timing:** add transponder ownership surrogate key ([32a6e08](https://www.github.com/asbjorjo/VeloTimer/commit/32a6e080ed80c8dcd9f42eac51e26869ffc6c3a4))

### Bug Fixes

* Move user migration to non-alpine ([bf2f1ba](https://www.github.com/asbjorjo/VeloTimer/commit/bf2f1ba5cb2627ca2e26304265a47c36cdfe6a38))

<a name="3.0.0-alpha.61"></a>

## [3.0.0-alpha.61](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.61) (2026-10-19)

### Features

* Add authentication to modules ([89b9df6](https://www.github.com/asbjorjo/VeloTimer/commit/89b9df66b7d9f1bb5ab2a012e03a728ebea1cc7d))
* Add basic functionality to modules for timing, statistics and facility setup ([ff5ec1f](https://www.github.com/asbjorjo/VeloTimer/commit/ff5ec1f5c9471c39e5b468cf3ebb04572ad493ab))
* Add client for keycloak account API ([9525e8f](https://www.github.com/asbjorjo/VeloTimer/commit/9525e8ff1b4214b67a6949537af290d297371b48))
* Add docker support to api host ([9117bd2](https://www.github.com/asbjorjo/VeloTimer/commit/9117bd247c9ab88883712320031edc84b89c913d))
* Add installation admin ([ae50882](https://www.github.com/asbjorjo/VeloTimer/commit/ae50882ca56540a5de09bbc24bd035ad155c6aec))
* Add service for migrating users from ([6f7cf5c](https://www.github.com/asbjorjo/VeloTimer/commit/6f7cf5c3aea54a0c47b8764de8d688f9763f028b))
* Add trace for loop status ([3552b9e](https://www.github.com/asbjorjo/VeloTimer/commit/3552b9e3aa6b6d28ba69823e7cca29d09dae3340))
* Allow unlinking providers ([ae38565](https://www.github.com/asbjorjo/VeloTimer/commit/ae38565f05a36240904b3e42b7aa557daff130da))
* Auto-generate all clients on build ([c889c91](https://www.github.com/asbjorjo/VeloTimer/commit/c889c91501b3687031ac7a9497f3aa9f02de11e6))
* Auto-generate API client ([abcd444](https://www.github.com/asbjorjo/VeloTimer/commit/abcd44443f08e573241b614e2ec1371a0c2c76e8))
* Extend token expiration duration to 7 days ([22b47e4](https://www.github.com/asbjorjo/VeloTimer/commit/22b47e4c8617e0a344caac1e25a58c8abf558257))
* Force build ([b145d6c](https://www.github.com/asbjorjo/VeloTimer/commit/b145d6cda65e15d2d0e8b2048443d7bbebbca3ff))
* Force rebuild ([2dc05bd](https://www.github.com/asbjorjo/VeloTimer/commit/2dc05bdbf7eadf131596eecf17dc0920a3259819))
* Force version ([024d3ab](https://www.github.com/asbjorjo/VeloTimer/commit/024d3ab46bc4346059e8c86a9c5e712c3e9bfe96))
* Generate OpenAPI specs at build ([d9cf32f](https://www.github.com/asbjorjo/VeloTimer/commit/d9cf32ff293a0d444385f190384e7774361770d1))
* Pass kc_action for application initiated actions ([6374fc2](https://www.github.com/asbjorjo/VeloTimer/commit/6374fc275448f2ddff5e5f4d14c5314a8761a56e))
* Show as offline if not seen last five minutes ([01323ab](https://www.github.com/asbjorjo/VeloTimer/commit/01323abc480a3ee13a4dc18028e3bcbda5437d17))
* Try to add link for social providers on account ([8adda6a](https://www.github.com/asbjorjo/VeloTimer/commit/8adda6a79da004b5c3f239fecde049d411f8f80a))
* Update installation last seen on loop status ([fc24a8d](https://www.github.com/asbjorjo/VeloTimer/commit/fc24a8d0264da29e5bd09ca6dd429764f589d469))
* User Duende library for token handling ([c1f070e](https://www.github.com/asbjorjo/VeloTimer/commit/c1f070e5e42ed2e221eca49698980ed77450ce34))
* **statistics:** add stats profile management API ([bfe7257](https://www.github.com/asbjorjo/VeloTimer/commit/bfe7257905674de81915896a15ddd5137581b7b1))
* **timing:** add transponder ownership endpoints ([b9fcc91](https://www.github.com/asbjorjo/VeloTimer/commit/b9fcc91c9d3f81813a42800425458a2efa3ef2e8))
* **users:** migrate profiles and transponder ownership ([b2cc3c7](https://www.github.com/asbjorjo/VeloTimer/commit/b2cc3c7560a16d5308e8a7ad4b2b719129cf06de))

### Bug Fixes

* Add azure messaging traces ([7ee0d16](https://www.github.com/asbjorjo/VeloTimer/commit/7ee0d1655ed96747cac6a8f7ae3e8512dd1f199c))
* Add DNS SRV service discovery ([1f86abe](https://www.github.com/asbjorjo/VeloTimer/commit/1f86abef685f5c8e68a4d7040d70ee0e7c56a822))
* Add explicit filter for otel loggin ([81ab2c4](https://www.github.com/asbjorjo/VeloTimer/commit/81ab2c482732de1a2f6b398742da8eef68499b33))
* Add forwarded headers from gateway ([bca0b8c](https://www.github.com/asbjorjo/VeloTimer/commit/bca0b8c6e6a3a5efe0578eda76cc11312e139485))
* Add generated API spec ([118e869](https://www.github.com/asbjorjo/VeloTimer/commit/118e8698fc3a671d6e1b2dc75c8f7f054a6e1a23))
* Add keycloak reference to services in apphost ([b5290e9](https://www.github.com/asbjorjo/VeloTimer/commit/b5290e94ad76153d6d77ce53820eca1557d92b96))
* Add logging to otlp ([c5dd92d](https://www.github.com/asbjorjo/VeloTimer/commit/c5dd92da5a67773cec861034ecc5452a78c7118d))
* Add package repository ([4f8a17f](https://www.github.com/asbjorjo/VeloTimer/commit/4f8a17fe30361335c1681640045f8162615ba860))
* Add suffic for dns srv service discovery ([ff15a1b](https://www.github.com/asbjorjo/VeloTimer/commit/ff15a1b147f1b4f6620b318def28259653068679))
* Add version to project ([fef4eab](https://www.github.com/asbjorjo/VeloTimer/commit/fef4eab2902c0337cc23f43d1bebfa0a1f086eef))
* Align package versions ([10d9694](https://www.github.com/asbjorjo/VeloTimer/commit/10d969425c845f4eaf04501982123edb2876a367))
* Align versions ([bec037f](https://www.github.com/asbjorjo/VeloTimer/commit/bec037f08f61d36179f77aa3f343d2ea7a5f8271))
* Apply https to development ([4c01816](https://www.github.com/asbjorjo/VeloTimer/commit/4c01816a3d06fd966bb2d089130c08f3ff12f542))
* Bump version ([dde23fb](https://www.github.com/asbjorjo/VeloTimer/commit/dde23fb9cb172ed264f11c8c30f46869147e08c4))
* Check if empty ([6034753](https://www.github.com/asbjorjo/VeloTimer/commit/603475376eec007c375d856fbf678b557485561c))
* Check value not null or empty ([d3b4946](https://www.github.com/asbjorjo/VeloTimer/commit/d3b49463ac4093166b10f097eba68fb6a364dd42))
* Conflict ([98c3834](https://www.github.com/asbjorjo/VeloTimer/commit/98c383488aee3c230ac74352ffa73874729fe87c))
* Conflict ([f953577](https://www.github.com/asbjorjo/VeloTimer/commit/f95357761015e9dde5f8d636eef6cff77e9bba1b))
* Container image and do not build test as container ([c5b86a8](https://www.github.com/asbjorjo/VeloTimer/commit/c5b86a8a1b0c3a86f6c1ec48cabaf373c95fbe84))
* Convert times to UTC before saving ([343bd17](https://www.github.com/asbjorjo/VeloTimer/commit/343bd176f81d4aab201b7b0289db601773b28b35))
* Correct URL for login/out ([e6ca92e](https://www.github.com/asbjorjo/VeloTimer/commit/e6ca92efb197962bb0456fdeb3beae8b74822b8e))
* Count laps for Christmas event on Red pursuit ([#100](https://www.github.com/asbjorjo/VeloTimer/issues/100)) ([52a721b](https://www.github.com/asbjorjo/VeloTimer/commit/52a721b70cc6b6dc191f39ab07e33d263655ee93))
* Desperate times ([786b688](https://www.github.com/asbjorjo/VeloTimer/commit/786b6882ef8a2ccffe8365ad0b4e8c0972d4ba3e))
* Do not call addopentelemetry to register meters and sources ([c1f82d0](https://www.github.com/asbjorjo/VeloTimer/commit/c1f82d0d168bb69e56a28e7bec2b3c5de379f57e))
* Do not include API assets in client ([9239a0f](https://www.github.com/asbjorjo/VeloTimer/commit/9239a0f27f2e67717af72c50beea09099222e142))
* Do not update last seen to earlier time ([0d30558](https://www.github.com/asbjorjo/VeloTimer/commit/0d30558bd0dd596195b06821fbbeb3256afe53b3))
* Do not use --include-symbols ([3450426](https://www.github.com/asbjorjo/VeloTimer/commit/3450426463e3b6aaf95bac5f2b922a1f486b7475))
* Drop ContainerRegistry from publish command ([e2c55f9](https://www.github.com/asbjorjo/VeloTimer/commit/e2c55f94ad21df4d8e1c96e65faeeaaebb37b138))
* Enable all sorts of endpoint resulotion ([cbd4e72](https://www.github.com/asbjorjo/VeloTimer/commit/cbd4e72dc422836afcb19346703822efd173994d))
* Expose installation last seen time in API ([fdbc09e](https://www.github.com/asbjorjo/VeloTimer/commit/fdbc09e22cb3db14f26e7927b543ee91f9853355))
* Force build ([2724ff7](https://www.github.com/asbjorjo/VeloTimer/commit/2724ff711d251cfd475dde4d0f3419ea787e918c))
* Force build ([017efe6](https://www.github.com/asbjorjo/VeloTimer/commit/017efe6f6b72485b98ce47b1d2917f24c76623be))
* Forgot the case of eternal ownership ([dedd55a](https://www.github.com/asbjorjo/VeloTimer/commit/dedd55a56b36f972f0426d5e1e22bf9cfa315ba4))
* Interceptor can go when instrumenting servicebus ([23e86d5](https://www.github.com/asbjorjo/VeloTimer/commit/23e86d5343cc234ce939d05aecbd0179c8d6e87f))
* Just force scheme to https ([d2b044b](https://www.github.com/asbjorjo/VeloTimer/commit/d2b044b2f1571d37b8bff0ae67588f09f5f6ab67))
* Just go back to defaults ([8d61cb7](https://www.github.com/asbjorjo/VeloTimer/commit/8d61cb7c1a6ad9aca8d87e923c95f48fda7c5006))
* Just use OpenAPI project reference.... ([b6e6189](https://www.github.com/asbjorjo/VeloTimer/commit/b6e6189bb82f7fb951fc716afcd8591c93cc31cf))
* Mockup some UI things ([c21346c](https://www.github.com/asbjorjo/VeloTimer/commit/c21346ca14981c9ae2e11a81f7fc4892469e9857))
* Move conversions to Label field ([b76ea8b](https://www.github.com/asbjorjo/VeloTimer/commit/b76ea8b9c73a8a14d8ddefa6182e002cbe8d4704))
* Move migration history to ef schema ([db3e856](https://www.github.com/asbjorjo/VeloTimer/commit/db3e856ba87f90c1d018e1639aad6911aca19141))
* Prefer connection string for keycloak, fallback only for development ([c2e24d6](https://www.github.com/asbjorjo/VeloTimer/commit/c2e24d6e7ecb0a8c10d4008d8223780f3f612aca))
* Prefix service name with velotime ([82f87b9](https://www.github.com/asbjorjo/VeloTimer/commit/82f87b918ee44f8b82f96318c164affd7ceddbbd))
* Re-run migrations ([9ec6bf7](https://www.github.com/asbjorjo/VeloTimer/commit/9ec6bf74298e1c042bf62555b00ed15e64233f28))
* Remove adding otel exporter to logging ([3536d3b](https://www.github.com/asbjorjo/VeloTimer/commit/3536d3b23cd30d3e78c843fa45ce131f304664da))
* Remove DNS SRV service discovery ([a5788ff](https://www.github.com/asbjorjo/VeloTimer/commit/a5788ff47003cd18324c48942e34eb40553192e9))
* Remove explicit filter for otel logs ([26955df](https://www.github.com/asbjorjo/VeloTimer/commit/26955dfe23d5bb87b6d412faed31ae55018486f5))
* Remove unused import ([ed273af](https://www.github.com/asbjorjo/VeloTimer/commit/ed273aff6e4ee6cc3d8cda8797bb957805998b48))
* Required for something ([7c0812d](https://www.github.com/asbjorjo/VeloTimer/commit/7c0812dc43da5a6bbaceb63c8d9f145409fca37c))
* Required for something ([d2ccb94](https://www.github.com/asbjorjo/VeloTimer/commit/d2ccb94b375db59b9ef40d1128b9f3512aed8fd3))
* See if publish runs ([5fb53e4](https://www.github.com/asbjorjo/VeloTimer/commit/5fb53e4369ce331a999d5931580d20e677a616f1))
* Send token with API requests ([a832b05](https://www.github.com/asbjorjo/VeloTimer/commit/a832b0557c339cd8416c731d33932656b758d383))
* Set authority explicitly outside development ([7e2acfc](https://www.github.com/asbjorjo/VeloTimer/commit/7e2acfc01a3714c2fd63f4867977a5aaa833f328))
* Set container image names ([88b9803](https://www.github.com/asbjorjo/VeloTimer/commit/88b9803c570167f8b75f6ff9d47e9675f5f29988))
* Switch all to aspnet base image ([cf9b6da](https://www.github.com/asbjorjo/VeloTimer/commit/cf9b6da3b7f573965c113327ea4babc9ed198f83))
* Tag all images with version ([b223691](https://www.github.com/asbjorjo/VeloTimer/commit/b22369105bd1fbb1d9f2e6bd23d70042326b1492))
* Token endpoint ([510aa67](https://www.github.com/asbjorjo/VeloTimer/commit/510aa67bae7158e0b013e0037df88aa8e4460b7b))
* Try explicit config of log export ([369bd1d](https://www.github.com/asbjorjo/VeloTimer/commit/369bd1d99de22dd8725b19bc125c5335db5d7993))
* Try to change order of otel registrations ([0ca8c25](https://www.github.com/asbjorjo/VeloTimer/commit/0ca8c253367af2941f4e6bec07bb827660f708b8))
* Update container base image to use alpine variant ([22d19cb](https://www.github.com/asbjorjo/VeloTimer/commit/22d19cbf98722e26e7cc567fcacf1fe08392856d))
* Update container base image to use alpine variant ([e37d678](https://www.github.com/asbjorjo/VeloTimer/commit/e37d6784c709d55d8e31194eb72157ab42e1378b))
* Update project file for container configuration ([9589900](https://www.github.com/asbjorjo/VeloTimer/commit/9589900a276a9929d7736d6e6de2527cb9f270c6))
* Update project file for container settings and globalization ([ba2c5a4](https://www.github.com/asbjorjo/VeloTimer/commit/ba2c5a4569913873467a324062e2acef706a7b9a))
* Use ([986cfea](https://www.github.com/asbjorjo/VeloTimer/commit/986cfea9d41583db70452bdcfddba12840322fe2))
* Use duende things, not keycloak ([6e4aef7](https://www.github.com/asbjorjo/VeloTimer/commit/6e4aef781533e0eba7c3fc4103671dcc12fc3075))
* Use http for internal services ([fe1854c](https://www.github.com/asbjorjo/VeloTimer/commit/fe1854cd62acc338daf69faefb5d3a4721ed60ef))
* Use parameterless constructor ([4986256](https://www.github.com/asbjorjo/VeloTimer/commit/498625638d7186c0f3ad855cb1c2e8916f08e8a8))
* Use snake case at runtime ([a15c2d1](https://www.github.com/asbjorjo/VeloTimer/commit/a15c2d1413b1f2a2ff063de53d1b64622c7ef7c8))
* Where to push images ([2701ebe](https://www.github.com/asbjorjo/VeloTimer/commit/2701ebe24c94b297451e9bbd5e478d30b44bcb65))
* Wrong case in filename ([06cccf3](https://www.github.com/asbjorjo/VeloTimer/commit/06cccf33539b110350b3ab6697c3ca9315936ed6))
* **api:** handle facility distance and statistics edge cases ([22a9380](https://www.github.com/asbjorjo/VeloTimer/commit/22a93808a39983113b1cc970663f2039c1aed642))
* **auth:** configure Keycloak token validation and scopes ([a5d79ce](https://www.github.com/asbjorjo/VeloTimer/commit/a5d79ceefba42e113ce83941e8e096360123edc2))
* **timing:** handle duplicate passings and transponder updates ([6e5a9c5](https://www.github.com/asbjorjo/VeloTimer/commit/6e5a9c501877b51546c95191f57812283a686e45))

<a name="3.0.0-alpha.59"></a>

## [3.0.0-alpha.59](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.59) (2026-06-03)

### Features

* Force version ([024d3ab](https://www.github.com/asbjorjo/VeloTimer/commit/024d3ab46bc4346059e8c86a9c5e712c3e9bfe96))

<a name="3.0.0-alpha.58"></a>

## [3.0.0-alpha.58](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.58) (2026-06-03)

### Features

* Force build ([b145d6c](https://www.github.com/asbjorjo/VeloTimer/commit/b145d6cda65e15d2d0e8b2048443d7bbebbca3ff))
* Force rebuild ([2dc05bd](https://www.github.com/asbjorjo/VeloTimer/commit/2dc05bdbf7eadf131596eecf17dc0920a3259819))

<a name="3.0.0-alpha.57"></a>

## [3.0.0-alpha.57](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.57) (2026-06-03)

### Features

* Add trace for loop status ([3552b9e](https://www.github.com/asbjorjo/VeloTimer/commit/3552b9e3aa6b6d28ba69823e7cca29d09dae3340))

<a name="3.0.0-alpha.56"></a>

## [3.0.0-alpha.56](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.56) (2026-06-03)

### Features

* Show as offline if not seen last five minutes ([01323ab](https://www.github.com/asbjorjo/VeloTimer/commit/01323abc480a3ee13a4dc18028e3bcbda5437d17))
* Update installation last seen on loop status ([fc24a8d](https://www.github.com/asbjorjo/VeloTimer/commit/fc24a8d0264da29e5bd09ca6dd429764f589d469))

<a name="3.0.0-alpha.55"></a>

## [3.0.0-alpha.55](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.55) (2026-06-03)

### Bug Fixes

* Expose installation last seen time in API ([fdbc09e](https://www.github.com/asbjorjo/VeloTimer/commit/fdbc09e22cb3db14f26e7927b543ee91f9853355))
* Use ([986cfea](https://www.github.com/asbjorjo/VeloTimer/commit/986cfea9d41583db70452bdcfddba12840322fe2))

<a name="3.0.0-alpha.54"></a>

## [3.0.0-alpha.54](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.54) (2026-06-01)

### Bug Fixes

* Check value not null or empty ([d3b4946](https://www.github.com/asbjorjo/VeloTimer/commit/d3b49463ac4093166b10f097eba68fb6a364dd42))
* Move conversions to Label field ([b76ea8b](https://www.github.com/asbjorjo/VeloTimer/commit/b76ea8b9c73a8a14d8ddefa6182e002cbe8d4704))

<a name="3.0.0-alpha.53"></a>

## [3.0.0-alpha.53](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.53) (2026-06-01)

### Bug Fixes

* Check if empty ([6034753](https://www.github.com/asbjorjo/VeloTimer/commit/603475376eec007c375d856fbf678b557485561c))

<a name="3.0.0-alpha.52"></a>

## [3.0.0-alpha.52](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.52) (2026-06-01)

### Bug Fixes

* Use parameterless constructor ([4986256](https://www.github.com/asbjorjo/VeloTimer/commit/498625638d7186c0f3ad855cb1c2e8916f08e8a8))

<a name="3.0.0-alpha.51"></a>

## [3.0.0-alpha.51](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.51) (2026-05-31)

### Features

* Add authentication to modules ([89b9df6](https://www.github.com/asbjorjo/VeloTimer/commit/89b9df66b7d9f1bb5ab2a012e03a728ebea1cc7d))
* Add basic functionality to modules for timing, statistics and facility setup ([ff5ec1f](https://www.github.com/asbjorjo/VeloTimer/commit/ff5ec1f5c9471c39e5b468cf3ebb04572ad493ab))
* Add client for keycloak account API ([9525e8f](https://www.github.com/asbjorjo/VeloTimer/commit/9525e8ff1b4214b67a6949537af290d297371b48))
* Add docker support to api host ([9117bd2](https://www.github.com/asbjorjo/VeloTimer/commit/9117bd247c9ab88883712320031edc84b89c913d))
* Add installation admin ([ae50882](https://www.github.com/asbjorjo/VeloTimer/commit/ae50882ca56540a5de09bbc24bd035ad155c6aec))
* Allow unlinking providers ([ae38565](https://www.github.com/asbjorjo/VeloTimer/commit/ae38565f05a36240904b3e42b7aa557daff130da))
* Auto-generate all clients on build ([c889c91](https://www.github.com/asbjorjo/VeloTimer/commit/c889c91501b3687031ac7a9497f3aa9f02de11e6))
* Auto-generate API client ([abcd444](https://www.github.com/asbjorjo/VeloTimer/commit/abcd44443f08e573241b614e2ec1371a0c2c76e8))
* Extend token expiration duration to 7 days ([22b47e4](https://www.github.com/asbjorjo/VeloTimer/commit/22b47e4c8617e0a344caac1e25a58c8abf558257))
* Generate OpenAPI specs at build ([d9cf32f](https://www.github.com/asbjorjo/VeloTimer/commit/d9cf32ff293a0d444385f190384e7774361770d1))
* Pass kc_action for application initiated actions ([6374fc2](https://www.github.com/asbjorjo/VeloTimer/commit/6374fc275448f2ddff5e5f4d14c5314a8761a56e))
* Try to add link for social providers on account ([8adda6a](https://www.github.com/asbjorjo/VeloTimer/commit/8adda6a79da004b5c3f239fecde049d411f8f80a))
* User Duende library for token handling ([c1f070e](https://www.github.com/asbjorjo/VeloTimer/commit/c1f070e5e42ed2e221eca49698980ed77450ce34))

### Bug Fixes

* Add azure messaging traces ([7ee0d16](https://www.github.com/asbjorjo/VeloTimer/commit/7ee0d1655ed96747cac6a8f7ae3e8512dd1f199c))
* Add DNS SRV service discovery ([1f86abe](https://www.github.com/asbjorjo/VeloTimer/commit/1f86abef685f5c8e68a4d7040d70ee0e7c56a822))
* Add explicit filter for otel loggin ([81ab2c4](https://www.github.com/asbjorjo/VeloTimer/commit/81ab2c482732de1a2f6b398742da8eef68499b33))
* Add forwarded headers from gateway ([bca0b8c](https://www.github.com/asbjorjo/VeloTimer/commit/bca0b8c6e6a3a5efe0578eda76cc11312e139485))
* Add generated API spec ([118e869](https://www.github.com/asbjorjo/VeloTimer/commit/118e8698fc3a671d6e1b2dc75c8f7f054a6e1a23))
* Add keycloak reference to services in apphost ([b5290e9](https://www.github.com/asbjorjo/VeloTimer/commit/b5290e94ad76153d6d77ce53820eca1557d92b96))
* Add logging to otlp ([c5dd92d](https://www.github.com/asbjorjo/VeloTimer/commit/c5dd92da5a67773cec861034ecc5452a78c7118d))
* Add package repository ([4f8a17f](https://www.github.com/asbjorjo/VeloTimer/commit/4f8a17fe30361335c1681640045f8162615ba860))
* Add suffic for dns srv service discovery ([ff15a1b](https://www.github.com/asbjorjo/VeloTimer/commit/ff15a1b147f1b4f6620b318def28259653068679))
* Add version to project ([fef4eab](https://www.github.com/asbjorjo/VeloTimer/commit/fef4eab2902c0337cc23f43d1bebfa0a1f086eef))
* Align package versions ([10d9694](https://www.github.com/asbjorjo/VeloTimer/commit/10d969425c845f4eaf04501982123edb2876a367))
* Align versions ([bec037f](https://www.github.com/asbjorjo/VeloTimer/commit/bec037f08f61d36179f77aa3f343d2ea7a5f8271))
* Apply https to development ([4c01816](https://www.github.com/asbjorjo/VeloTimer/commit/4c01816a3d06fd966bb2d089130c08f3ff12f542))
* Bump version ([dde23fb](https://www.github.com/asbjorjo/VeloTimer/commit/dde23fb9cb172ed264f11c8c30f46869147e08c4))
* Conflict ([98c3834](https://www.github.com/asbjorjo/VeloTimer/commit/98c383488aee3c230ac74352ffa73874729fe87c))
* Conflict ([f953577](https://www.github.com/asbjorjo/VeloTimer/commit/f95357761015e9dde5f8d636eef6cff77e9bba1b))
* Container image and do not build test as container ([c5b86a8](https://www.github.com/asbjorjo/VeloTimer/commit/c5b86a8a1b0c3a86f6c1ec48cabaf373c95fbe84))
* Correct URL for login/out ([e6ca92e](https://www.github.com/asbjorjo/VeloTimer/commit/e6ca92efb197962bb0456fdeb3beae8b74822b8e))
* Count laps for Christmas event on Red pursuit ([#100](https://www.github.com/asbjorjo/VeloTimer/issues/100)) ([52a721b](https://www.github.com/asbjorjo/VeloTimer/commit/52a721b70cc6b6dc191f39ab07e33d263655ee93))
* Desperate times ([786b688](https://www.github.com/asbjorjo/VeloTimer/commit/786b6882ef8a2ccffe8365ad0b4e8c0972d4ba3e))
* Do not call addopentelemetry to register meters and sources ([c1f82d0](https://www.github.com/asbjorjo/VeloTimer/commit/c1f82d0d168bb69e56a28e7bec2b3c5de379f57e))
* Do not include API assets in client ([9239a0f](https://www.github.com/asbjorjo/VeloTimer/commit/9239a0f27f2e67717af72c50beea09099222e142))
* Do not use --include-symbols ([3450426](https://www.github.com/asbjorjo/VeloTimer/commit/3450426463e3b6aaf95bac5f2b922a1f486b7475))
* Drop ContainerRegistry from publish command ([e2c55f9](https://www.github.com/asbjorjo/VeloTimer/commit/e2c55f94ad21df4d8e1c96e65faeeaaebb37b138))
* Enable all sorts of endpoint resulotion ([cbd4e72](https://www.github.com/asbjorjo/VeloTimer/commit/cbd4e72dc422836afcb19346703822efd173994d))
* Force build ([2724ff7](https://www.github.com/asbjorjo/VeloTimer/commit/2724ff711d251cfd475dde4d0f3419ea787e918c))
* Force build ([017efe6](https://www.github.com/asbjorjo/VeloTimer/commit/017efe6f6b72485b98ce47b1d2917f24c76623be))
* Forgot the case of eternal ownership ([dedd55a](https://www.github.com/asbjorjo/VeloTimer/commit/dedd55a56b36f972f0426d5e1e22bf9cfa315ba4))
* Interceptor can go when instrumenting servicebus ([23e86d5](https://www.github.com/asbjorjo/VeloTimer/commit/23e86d5343cc234ce939d05aecbd0179c8d6e87f))
* Just force scheme to https ([d2b044b](https://www.github.com/asbjorjo/VeloTimer/commit/d2b044b2f1571d37b8bff0ae67588f09f5f6ab67))
* Just go back to defaults ([8d61cb7](https://www.github.com/asbjorjo/VeloTimer/commit/8d61cb7c1a6ad9aca8d87e923c95f48fda7c5006))
* Just use OpenAPI project reference.... ([b6e6189](https://www.github.com/asbjorjo/VeloTimer/commit/b6e6189bb82f7fb951fc716afcd8591c93cc31cf))
* Mockup some UI things ([c21346c](https://www.github.com/asbjorjo/VeloTimer/commit/c21346ca14981c9ae2e11a81f7fc4892469e9857))
* Move migration history to ef schema ([db3e856](https://www.github.com/asbjorjo/VeloTimer/commit/db3e856ba87f90c1d018e1639aad6911aca19141))
* Prefix service name with velotime ([82f87b9](https://www.github.com/asbjorjo/VeloTimer/commit/82f87b918ee44f8b82f96318c164affd7ceddbbd))
* Re-run migrations ([9ec6bf7](https://www.github.com/asbjorjo/VeloTimer/commit/9ec6bf74298e1c042bf62555b00ed15e64233f28))
* Remove adding otel exporter to logging ([3536d3b](https://www.github.com/asbjorjo/VeloTimer/commit/3536d3b23cd30d3e78c843fa45ce131f304664da))
* Remove DNS SRV service discovery ([a5788ff](https://www.github.com/asbjorjo/VeloTimer/commit/a5788ff47003cd18324c48942e34eb40553192e9))
* Remove explicit filter for otel logs ([26955df](https://www.github.com/asbjorjo/VeloTimer/commit/26955dfe23d5bb87b6d412faed31ae55018486f5))
* Remove unused import ([ed273af](https://www.github.com/asbjorjo/VeloTimer/commit/ed273aff6e4ee6cc3d8cda8797bb957805998b48))
* Required for something ([7c0812d](https://www.github.com/asbjorjo/VeloTimer/commit/7c0812dc43da5a6bbaceb63c8d9f145409fca37c))
* Required for something ([d2ccb94](https://www.github.com/asbjorjo/VeloTimer/commit/d2ccb94b375db59b9ef40d1128b9f3512aed8fd3))
* See if publish runs ([5fb53e4](https://www.github.com/asbjorjo/VeloTimer/commit/5fb53e4369ce331a999d5931580d20e677a616f1))
* Send token with API requests ([a832b05](https://www.github.com/asbjorjo/VeloTimer/commit/a832b0557c339cd8416c731d33932656b758d383))
* Set authority explicitly outside development ([7e2acfc](https://www.github.com/asbjorjo/VeloTimer/commit/7e2acfc01a3714c2fd63f4867977a5aaa833f328))
* Set container image names ([88b9803](https://www.github.com/asbjorjo/VeloTimer/commit/88b9803c570167f8b75f6ff9d47e9675f5f29988))
* Switch all to aspnet base image ([cf9b6da](https://www.github.com/asbjorjo/VeloTimer/commit/cf9b6da3b7f573965c113327ea4babc9ed198f83))
* Tag all images with version ([b223691](https://www.github.com/asbjorjo/VeloTimer/commit/b22369105bd1fbb1d9f2e6bd23d70042326b1492))
* Token endpoint ([510aa67](https://www.github.com/asbjorjo/VeloTimer/commit/510aa67bae7158e0b013e0037df88aa8e4460b7b))
* Try explicit config of log export ([369bd1d](https://www.github.com/asbjorjo/VeloTimer/commit/369bd1d99de22dd8725b19bc125c5335db5d7993))
* Try to change order of otel registrations ([0ca8c25](https://www.github.com/asbjorjo/VeloTimer/commit/0ca8c253367af2941f4e6bec07bb827660f708b8))
* Update container base image to use alpine variant ([22d19cb](https://www.github.com/asbjorjo/VeloTimer/commit/22d19cbf98722e26e7cc567fcacf1fe08392856d))
* Update container base image to use alpine variant ([e37d678](https://www.github.com/asbjorjo/VeloTimer/commit/e37d6784c709d55d8e31194eb72157ab42e1378b))
* Update project file for container configuration ([9589900](https://www.github.com/asbjorjo/VeloTimer/commit/9589900a276a9929d7736d6e6de2527cb9f270c6))
* Update project file for container settings and globalization ([ba2c5a4](https://www.github.com/asbjorjo/VeloTimer/commit/ba2c5a4569913873467a324062e2acef706a7b9a))
* Use duende things, not keycloak ([6e4aef7](https://www.github.com/asbjorjo/VeloTimer/commit/6e4aef781533e0eba7c3fc4103671dcc12fc3075))
* Use http for internal services ([fe1854c](https://www.github.com/asbjorjo/VeloTimer/commit/fe1854cd62acc338daf69faefb5d3a4721ed60ef))
* Use snake case at runtime ([a15c2d1](https://www.github.com/asbjorjo/VeloTimer/commit/a15c2d1413b1f2a2ff063de53d1b64622c7ef7c8))
* Where to push images ([2701ebe](https://www.github.com/asbjorjo/VeloTimer/commit/2701ebe24c94b297451e9bbd5e478d30b44bcb65))
* Wrong case in filename ([06cccf3](https://www.github.com/asbjorjo/VeloTimer/commit/06cccf33539b110350b3ab6697c3ca9315936ed6))

<a name="3.0.0-alpha.51"></a>

## [3.0.0-alpha.51](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.51) (2026-06-01)

### Features

* Add installation admin ([ae50882](https://www.github.com/asbjorjo/VeloTimer/commit/ae50882ca56540a5de09bbc24bd035ad155c6aec))

<a name="3.0.0-alpha.50"></a>

## [3.0.0-alpha.50](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.50) (2026-06-01)

### Features

* Add installation admin ([ae50882](https://www.github.com/asbjorjo/VeloTimer/commit/ae50882ca56540a5de09bbc24bd035ad155c6aec))

### Bug Fixes

* Force build ([2724ff7](https://www.github.com/asbjorjo/VeloTimer/commit/2724ff711d251cfd475dde4d0f3419ea787e918c))

<a name="3.0.0-alpha.49"></a>

## [3.0.0-alpha.49](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.49) (2026-03-25)

### Bug Fixes

* Just use OpenAPI project reference.... ([b6e6189](https://www.github.com/asbjorjo/VeloTimer/commit/b6e6189bb82f7fb951fc716afcd8591c93cc31cf))

<a name="3.0.0-alpha.48"></a>

## [3.0.0-alpha.48](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.48) (2026-03-25)

### Bug Fixes

* Do not include API assets in client ([9239a0f](https://www.github.com/asbjorjo/VeloTimer/commit/9239a0f27f2e67717af72c50beea09099222e142))

<a name="3.0.0-alpha.47"></a>

## [3.0.0-alpha.47](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.47) (2026-03-25)

### Bug Fixes

* Required for something ([7c0812d](https://www.github.com/asbjorjo/VeloTimer/commit/7c0812dc43da5a6bbaceb63c8d9f145409fca37c))

<a name="3.0.0-alpha.46"></a>

## [3.0.0-alpha.46](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.46) (2026-03-25)

### Features

* Auto-generate all clients on build ([c889c91](https://www.github.com/asbjorjo/VeloTimer/commit/c889c91501b3687031ac7a9497f3aa9f02de11e6))

### Bug Fixes

* Add version to project ([fef4eab](https://www.github.com/asbjorjo/VeloTimer/commit/fef4eab2902c0337cc23f43d1bebfa0a1f086eef))
* Wrong case in filename ([06cccf3](https://www.github.com/asbjorjo/VeloTimer/commit/06cccf33539b110350b3ab6697c3ca9315936ed6))

<a name="3.0.0-alpha.45"></a>

## [3.0.0-alpha.45](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.45) (2026-03-23)

### Features

* Auto-generate API client ([abcd444](https://www.github.com/asbjorjo/VeloTimer/commit/abcd44443f08e573241b614e2ec1371a0c2c76e8))
* Generate OpenAPI specs at build ([d9cf32f](https://www.github.com/asbjorjo/VeloTimer/commit/d9cf32ff293a0d444385f190384e7774361770d1))

### Bug Fixes

* Add generated API spec ([118e869](https://www.github.com/asbjorjo/VeloTimer/commit/118e8698fc3a671d6e1b2dc75c8f7f054a6e1a23))
* Align versions ([bec037f](https://www.github.com/asbjorjo/VeloTimer/commit/bec037f08f61d36179f77aa3f343d2ea7a5f8271))

<a name="3.0.0-alpha.44"></a>

## [3.0.0-alpha.44](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.44) (2026-03-16)

### Features

* Extend token expiration duration to 7 days ([22b47e4](https://www.github.com/asbjorjo/VeloTimer/commit/22b47e4c8617e0a344caac1e25a58c8abf558257))

<a name="3.0.0-alpha.43"></a>

## [3.0.0-alpha.43](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.43) (2026-03-15)

### Features

* Allow unlinking providers ([ae38565](https://www.github.com/asbjorjo/VeloTimer/commit/ae38565f05a36240904b3e42b7aa557daff130da))
* Pass kc_action for application initiated actions ([6374fc2](https://www.github.com/asbjorjo/VeloTimer/commit/6374fc275448f2ddff5e5f4d14c5314a8761a56e))

### Bug Fixes

* Correct URL for login/out ([e6ca92e](https://www.github.com/asbjorjo/VeloTimer/commit/e6ca92efb197962bb0456fdeb3beae8b74822b8e))

<a name="3.0.0-alpha.42"></a>

## [3.0.0-alpha.42](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.42) (2026-03-15)

### Features

* Try to add link for social providers on account ([8adda6a](https://www.github.com/asbjorjo/VeloTimer/commit/8adda6a79da004b5c3f239fecde049d411f8f80a))

<a name="3.0.0-alpha.41"></a>

## [3.0.0-alpha.41](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.41) (2026-03-15)

### Bug Fixes

* Token endpoint ([510aa67](https://www.github.com/asbjorjo/VeloTimer/commit/510aa67bae7158e0b013e0037df88aa8e4460b7b))

<a name="3.0.0-alpha.40"></a>

## [3.0.0-alpha.40](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.40) (2026-03-15)

### Bug Fixes

* Use duende things, not keycloak ([6e4aef7](https://www.github.com/asbjorjo/VeloTimer/commit/6e4aef781533e0eba7c3fc4103671dcc12fc3075))

<a name="3.0.0-alpha.39"></a>

## [3.0.0-alpha.39](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.39) (2026-03-15)

### Bug Fixes

* Add keycloak reference to services in apphost ([b5290e9](https://www.github.com/asbjorjo/VeloTimer/commit/b5290e94ad76153d6d77ce53820eca1557d92b96))

<a name="3.0.0-alpha.38"></a>

## [3.0.0-alpha.38](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.38) (2026-03-15)

### Bug Fixes

* Align package versions ([10d9694](https://www.github.com/asbjorjo/VeloTimer/commit/10d969425c845f4eaf04501982123edb2876a367))
* Remove unused import ([ed273af](https://www.github.com/asbjorjo/VeloTimer/commit/ed273aff6e4ee6cc3d8cda8797bb957805998b48))
* Send token with API requests ([a832b05](https://www.github.com/asbjorjo/VeloTimer/commit/a832b0557c339cd8416c731d33932656b758d383))

<a name="3.0.0-alpha.37"></a>

## [3.0.0-alpha.37](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.37) (2026-03-14)

### Bug Fixes

* Set authority explicitly outside development ([7e2acfc](https://www.github.com/asbjorjo/VeloTimer/commit/7e2acfc01a3714c2fd63f4867977a5aaa833f328))

<a name="3.0.0-alpha.36"></a>

## [3.0.0-alpha.36](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.36) (2026-03-14)

### Features

* Add authentication to modules ([89b9df6](https://www.github.com/asbjorjo/VeloTimer/commit/89b9df66b7d9f1bb5ab2a012e03a728ebea1cc7d))

<a name="3.0.0-alpha.35"></a>

## [3.0.0-alpha.35](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.35) (2026-03-12)

### Features

* User Duende library for token handling ([c1f070e](https://www.github.com/asbjorjo/VeloTimer/commit/c1f070e5e42ed2e221eca49698980ed77450ce34))

<a name="3.0.0-alpha.34"></a>

## [3.0.0-alpha.34](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.34) (2026-03-11)

### Features

* Add client for keycloak account API ([9525e8f](https://www.github.com/asbjorjo/VeloTimer/commit/9525e8ff1b4214b67a6949537af290d297371b48))

### Bug Fixes

* Conflict ([98c3834](https://www.github.com/asbjorjo/VeloTimer/commit/98c383488aee3c230ac74352ffa73874729fe87c))
* Mockup some UI things ([c21346c](https://www.github.com/asbjorjo/VeloTimer/commit/c21346ca14981c9ae2e11a81f7fc4892469e9857))

<a name="3.0.0-alpha.33"></a>

## [3.0.0-alpha.33](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.33) (2026-03-09)

### Bug Fixes

* Force build ([017efe6](https://www.github.com/asbjorjo/VeloTimer/commit/017efe6f6b72485b98ce47b1d2917f24c76623be))

<a name="3.0.0-alpha.32"></a>

## [3.0.0-alpha.32](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.32) (2026-03-03)

### Bug Fixes

* Apply https to development ([4c01816](https://www.github.com/asbjorjo/VeloTimer/commit/4c01816a3d06fd966bb2d089130c08f3ff12f542))

<a name="3.0.0-alpha.31"></a>

## [3.0.0-alpha.31](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.31) (2026-03-03)

### Bug Fixes

* Just force scheme to https ([d2b044b](https://www.github.com/asbjorjo/VeloTimer/commit/d2b044b2f1571d37b8bff0ae67588f09f5f6ab67))

<a name="3.0.0-alpha.30"></a>

## [3.0.0-alpha.30](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.30) (2026-03-03)

### Bug Fixes

* Add forwarded headers from gateway ([bca0b8c](https://www.github.com/asbjorjo/VeloTimer/commit/bca0b8c6e6a3a5efe0578eda76cc11312e139485))

<a name="3.0.0-alpha.29"></a>

## [3.0.0-alpha.29](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.29) (2026-03-03)

### Bug Fixes

* Interceptor can go when instrumenting servicebus ([23e86d5](https://www.github.com/asbjorjo/VeloTimer/commit/23e86d5343cc234ce939d05aecbd0179c8d6e87f))

<a name="3.0.0-alpha.28"></a>

## [3.0.0-alpha.28](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.28) (2026-03-02)

### Bug Fixes

* Add azure messaging traces ([7ee0d16](https://www.github.com/asbjorjo/VeloTimer/commit/7ee0d1655ed96747cac6a8f7ae3e8512dd1f199c))
* Conflict ([f953577](https://www.github.com/asbjorjo/VeloTimer/commit/f95357761015e9dde5f8d636eef6cff77e9bba1b))
* Remove DNS SRV service discovery ([a5788ff](https://www.github.com/asbjorjo/VeloTimer/commit/a5788ff47003cd18324c48942e34eb40553192e9))

<a name="3.0.0-alpha.27"></a>

## [3.0.0-alpha.27](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.27) (2026-02-28)

### Bug Fixes

* Remove explicit filter for otel logs ([26955df](https://www.github.com/asbjorjo/VeloTimer/commit/26955dfe23d5bb87b6d412faed31ae55018486f5))

<a name="3.0.0-alpha.26"></a>

## [3.0.0-alpha.26](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.26) (2026-02-28)

### Bug Fixes

* Add explicit filter for otel loggin ([81ab2c4](https://www.github.com/asbjorjo/VeloTimer/commit/81ab2c482732de1a2f6b398742da8eef68499b33))

<a name="3.0.0-alpha.25"></a>

## [3.0.0-alpha.25](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.25) (2026-02-28)

### Bug Fixes

* Do not call addopentelemetry to register meters and sources ([c1f82d0](https://www.github.com/asbjorjo/VeloTimer/commit/c1f82d0d168bb69e56a28e7bec2b3c5de379f57e))
* Just go back to defaults ([8d61cb7](https://www.github.com/asbjorjo/VeloTimer/commit/8d61cb7c1a6ad9aca8d87e923c95f48fda7c5006))

<a name="3.0.0-alpha.24"></a>

## [3.0.0-alpha.24](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.24) (2026-02-28)

### Bug Fixes

* Desperate times ([786b688](https://www.github.com/asbjorjo/VeloTimer/commit/786b6882ef8a2ccffe8365ad0b4e8c0972d4ba3e))

<a name="3.0.0-alpha.23"></a>

## [3.0.0-alpha.23](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.23) (2026-02-28)

### Bug Fixes

* Try explicit config of log export ([369bd1d](https://www.github.com/asbjorjo/VeloTimer/commit/369bd1d99de22dd8725b19bc125c5335db5d7993))

<a name="3.0.0-alpha.22"></a>

## [3.0.0-alpha.22](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.22) (2026-02-28)

### Bug Fixes

* Remove adding otel exporter to logging ([3536d3b](https://www.github.com/asbjorjo/VeloTimer/commit/3536d3b23cd30d3e78c843fa45ce131f304664da))

<a name="3.0.0-alpha.21"></a>

## [3.0.0-alpha.21](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.21) (2026-02-28)

### Bug Fixes

* Try to change order of otel registrations ([0ca8c25](https://www.github.com/asbjorjo/VeloTimer/commit/0ca8c253367af2941f4e6bec07bb827660f708b8))

<a name="3.0.0-alpha.20"></a>

## [3.0.0-alpha.20](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.20) (2026-02-28)

### Bug Fixes

* Add logging to otlp ([c5dd92d](https://www.github.com/asbjorjo/VeloTimer/commit/c5dd92da5a67773cec861034ecc5452a78c7118d))

<a name="3.0.0-alpha.19"></a>

## [3.0.0-alpha.19](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.19) (2026-02-28)

### Bug Fixes

* Add suffic for dns srv service discovery ([ff15a1b](https://www.github.com/asbjorjo/VeloTimer/commit/ff15a1b147f1b4f6620b318def28259653068679))

<a name="3.0.0-alpha.18"></a>

## [3.0.0-alpha.18](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.18) (2026-02-22)

### Bug Fixes

* Use http for internal services ([fe1854c](https://www.github.com/asbjorjo/VeloTimer/commit/fe1854cd62acc338daf69faefb5d3a4721ed60ef))

<a name="3.0.0-alpha.17"></a>

## [3.0.0-alpha.17](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.17) (2026-02-22)

### Bug Fixes

* Prefix service name with velotime ([82f87b9](https://www.github.com/asbjorjo/VeloTimer/commit/82f87b918ee44f8b82f96318c164affd7ceddbbd))

<a name="3.0.0-alpha.16"></a>

## [3.0.0-alpha.16](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.16) (2026-02-22)

### Bug Fixes

* Enable all sorts of endpoint resulotion ([cbd4e72](https://www.github.com/asbjorjo/VeloTimer/commit/cbd4e72dc422836afcb19346703822efd173994d))

<a name="3.0.0-alpha.15"></a>

## [3.0.0-alpha.15](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.15) (2026-02-22)

### Bug Fixes

* Add DNS SRV service discovery ([1f86abe](https://www.github.com/asbjorjo/VeloTimer/commit/1f86abef685f5c8e68a4d7040d70ee0e7c56a822))

<a name="3.0.0-alpha.14"></a>

## [3.0.0-alpha.14](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.14) (2026-02-22)

### Bug Fixes

* Use snake case at runtime ([a15c2d1](https://www.github.com/asbjorjo/VeloTimer/commit/a15c2d1413b1f2a2ff063de53d1b64622c7ef7c8))

<a name="3.0.0-alpha.13"></a>

## [3.0.0-alpha.13](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.13) (2026-02-22)

### Bug Fixes

* Re-run migrations ([9ec6bf7](https://www.github.com/asbjorjo/VeloTimer/commit/9ec6bf74298e1c042bf62555b00ed15e64233f28))

<a name="3.0.0-alpha.12"></a>

## [3.0.0-alpha.12](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.12) (2026-02-22)

### Bug Fixes

* Move migration history to ef schema ([db3e856](https://www.github.com/asbjorjo/VeloTimer/commit/db3e856ba87f90c1d018e1639aad6911aca19141))
* Tag all images with version ([b223691](https://www.github.com/asbjorjo/VeloTimer/commit/b22369105bd1fbb1d9f2e6bd23d70042326b1492))
* Update project file for container settings and globalization ([ba2c5a4](https://www.github.com/asbjorjo/VeloTimer/commit/ba2c5a4569913873467a324062e2acef706a7b9a))

<a name="3.0.0-alpha.11"></a>

## [3.0.0-alpha.11](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.11) (2026-02-16)

### Bug Fixes

* Update container base image to use alpine variant ([22d19cb](https://www.github.com/asbjorjo/VeloTimer/commit/22d19cbf98722e26e7cc567fcacf1fe08392856d))
* Update container base image to use alpine variant ([e37d678](https://www.github.com/asbjorjo/VeloTimer/commit/e37d6784c709d55d8e31194eb72157ab42e1378b))

<a name="3.0.0-alpha.10"></a>

## [3.0.0-alpha.10](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.10) (2026-02-16)

### Bug Fixes

* Update project file for container configuration ([9589900](https://www.github.com/asbjorjo/VeloTimer/commit/9589900a276a9929d7736d6e6de2527cb9f270c6))

<a name="3.0.0-alpha.9"></a>

## [3.0.0-alpha.9](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.9) (2026-02-15)

### Bug Fixes

* Switch all to aspnet base image ([cf9b6da](https://www.github.com/asbjorjo/VeloTimer/commit/cf9b6da3b7f573965c113327ea4babc9ed198f83))

<a name="3.0.0-alpha.8"></a>

## [3.0.0-alpha.8](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.8) (2026-02-15)

### Features

* Add basic functionality to modules for timing, statistics and facility setup ([ff5ec1f](https://www.github.com/asbjorjo/VeloTimer/commit/ff5ec1f5c9471c39e5b468cf3ebb04572ad493ab))
* Add docker support to api host ([9117bd2](https://www.github.com/asbjorjo/VeloTimer/commit/9117bd247c9ab88883712320031edc84b89c913d))

### Bug Fixes

* Add package repository ([4f8a17f](https://www.github.com/asbjorjo/VeloTimer/commit/4f8a17fe30361335c1681640045f8162615ba860))
* Container image and do not build test as container ([c5b86a8](https://www.github.com/asbjorjo/VeloTimer/commit/c5b86a8a1b0c3a86f6c1ec48cabaf373c95fbe84))
* Count laps for Christmas event on Red pursuit ([#100](https://www.github.com/asbjorjo/VeloTimer/issues/100)) ([52a721b](https://www.github.com/asbjorjo/VeloTimer/commit/52a721b70cc6b6dc191f39ab07e33d263655ee93))
* Do not use --include-symbols ([3450426](https://www.github.com/asbjorjo/VeloTimer/commit/3450426463e3b6aaf95bac5f2b922a1f486b7475))
* Drop ContainerRegistry from publish command ([e2c55f9](https://www.github.com/asbjorjo/VeloTimer/commit/e2c55f94ad21df4d8e1c96e65faeeaaebb37b138))
* Forgot the case of eternal ownership ([dedd55a](https://www.github.com/asbjorjo/VeloTimer/commit/dedd55a56b36f972f0426d5e1e22bf9cfa315ba4))
* See if publish runs ([5fb53e4](https://www.github.com/asbjorjo/VeloTimer/commit/5fb53e4369ce331a999d5931580d20e677a616f1))
* Set container image names ([88b9803](https://www.github.com/asbjorjo/VeloTimer/commit/88b9803c570167f8b75f6ff9d47e9675f5f29988))
* Where to push images ([2701ebe](https://www.github.com/asbjorjo/VeloTimer/commit/2701ebe24c94b297451e9bbd5e478d30b44bcb65))

<a name="3.0.0-alpha.4"></a>

## [3.0.0-alpha.4](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.4) (2026-02-15)

### Features

* Add basic functionality to modules for timing, statistics and facility setup ([ff5ec1f](https://www.github.com/asbjorjo/VeloTimer/commit/ff5ec1f5c9471c39e5b468cf3ebb04572ad493ab))
* Add docker support to api host ([9117bd2](https://www.github.com/asbjorjo/VeloTimer/commit/9117bd247c9ab88883712320031edc84b89c913d))

### Bug Fixes

* Add package repository ([4f8a17f](https://www.github.com/asbjorjo/VeloTimer/commit/4f8a17fe30361335c1681640045f8162615ba860))
* Count laps for Christmas event on Red pursuit ([#100](https://www.github.com/asbjorjo/VeloTimer/issues/100)) ([52a721b](https://www.github.com/asbjorjo/VeloTimer/commit/52a721b70cc6b6dc191f39ab07e33d263655ee93))
* Do not use --include-symbols ([3450426](https://www.github.com/asbjorjo/VeloTimer/commit/3450426463e3b6aaf95bac5f2b922a1f486b7475))
* Forgot the case of eternal ownership ([dedd55a](https://www.github.com/asbjorjo/VeloTimer/commit/dedd55a56b36f972f0426d5e1e22bf9cfa315ba4))
* See if publish runs ([5fb53e4](https://www.github.com/asbjorjo/VeloTimer/commit/5fb53e4369ce331a999d5931580d20e677a616f1))
* Where to push images ([2701ebe](https://www.github.com/asbjorjo/VeloTimer/commit/2701ebe24c94b297451e9bbd5e478d30b44bcb65))

<a name="3.0.0-alpha.0"></a>

## [3.0.0-alpha.0](https://www.github.com/asbjorjo/VeloTimer/releases/tag/v3.0.0-alpha.0) (2026-02-15)
