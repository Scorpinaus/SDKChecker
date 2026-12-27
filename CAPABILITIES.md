# SDKChecker Windows capability matrix

**I** means implemented within the stated limits. **P** means planned only, subject to separate approval. **U** means unsupported in this scope. Every planned row has zero current support from that provider. The two tables use the same provider order.

## Discovery and matching

| Provider | Installation detection | Version identification | Active environment | Project discovery | Installation matching |
| --- | --- | --- | --- | --- | --- |
| .NET | I registered and standard hosts | I SDK and runtime listings | U active host | I csproj, fsproj, vbproj | I scoped global.json and supported roll-forward rules |
| Node.js | I Windows roots, PATH, NVM | I PE metadata | I first PATH executable and separate NVM hint | I package.json and workspace subsets | I engines, Volta, .nvmrc and .node-version |
| Python | I PEP 514, PATH, local venv | I PE and environment metadata | I first PATH executable | I pyproject.toml and requirements.txt | I adjacent interpreter or explicit VS Code default |
| Java/JDK · WI-020 | I Windows Java and Eclipse Adoptium roots, `JAVA_HOME`, absolute local PATH and verified aliases | I release metadata and PE architecture, JDK and JRE evidence | I first PATH runtime and compiler, separate configured `JAVA_HOME` | I Java sources, build-root grouping and literal module descriptors | I inferred JDK matches for supported scoped `.sdkmanrc` pins, unresolved candidates with incomplete or ambiguous evidence |
| Gradle · WI-021 | I `GRADLE_HOME`, local PATH and extracted `GRADLE_USER_HOME` or default wrapper caches | I `gradle.bat` and launcher JAR name | I first PATH launcher, separate SDKMAN! hint and wrapper intent | I Kotlin and Groovy settings and builds, literal includes | I exact wrapper version and bin/all cache type, separate configured JVM and compiler matches |
| Maven · WI-022 | I `MAVEN_HOME`, `M2_HOME`, local PATH and extracted default wrapper caches | I core JAR name and embedded Maven coordinates | I first observed PATH `mvn.cmd`, separate wrapper and SDKMAN! declarations | I local POMs and literal links to scanned modules | I wrapper-cache version, SDKMAN! and local Enforcer evidence. Approved `toolchains.xml` can link a literal request to an observed JDK |
| Rust · WI-023 | I rustup homes, Cargo proxies and PATH | I manifest compiler release, commit and Windows host | I scoped rustup precedence, U actual CLI | I Cargo packages and workspace members | I inferred channel or exact pin, host and minimum checks |
| Go · WI-024 | I Program Files, GOROOT hint, PATH and versioned launchers with matching user SDK trees | I VERSION first line and Windows PE architecture | I first PATH executable, process, GOENV and bundled defaults | I go.mod and go.work with literal use entries | I inferred local, fixed, auto and path choices from observed tools |
| C/C++ · WI-025 | P MSVC, LLVM, MSYS2 | P compiler and toolset | P PATH and developer shell hints | P vcxproj, CMake | P preset, toolset and target |
| Dart · WI-026 | I standalone, Chocolatey layouts and Flutter caches | I version file or Dart PE product version and PE architecture | I PATH order, Flutter and FVM ownership hints, U actual activation | I pubspec and literal workspace members | I unique stable SDK satisfying shared constraints |
| Flutter · WI-027 | I Windows PATH, explicit roots and FVM cache | I cached framework, channel and revision | I PATH order and nearest scoped .fvmrc, U activation | I pubspec SDK dependency | I unique framework and bundled Dart pair |
| PHP · WI-028 | P CLI roots and Herd | P PE and build metadata | P PATH, U server runtime | P composer.json and sources | P PHP constraints |
| Composer · WI-029 | P launchers and PHARs | P known release hashes | P launcher order | P manifest and lock evidence | P explicit CLI requirements |

Active means evidence about a specific environment. A first executable on the process PATH cannot establish IDE, shell or project behavior. A configured default can be confirmed while actual use remains unknown. See the [current implementation limits](README.md#dependencies).

## Dependency and update support

| Provider | Dependency analysis | Available versions | Update impact | Advisory | Direct |
| --- | --- | --- | --- | --- | --- |
| .NET | I literal NuGet, locks, assets, local metadata | I channel heads and NuGet | I SDK and package rules, U runtime guarantees | I | U |
| Node.js | I npm declarations, locks and local packages | I Node releases and npm | I runtime and package ranges | I | U |
| Python | I simple requirements, locks and local distributions | I Python downloads and PyPI | I package clauses, U interpreter compatibility | I | U |
| Java/JDK · WI-020 | I literal `requires` edges with modifiers, U artifact resolution | I Windows Temurin HotSpot GA by feature, architecture and JDK/JRE | I vendor and version pin impact, U project activation and binary compatibility | I | U |
| Gradle · WI-021 | I literal coordinates and configuration locks, U artifact installation | I Gradle current stable | I wrapper pin and separate run and compile JVM checks | I | U |
| Maven · WI-022 | I direct and managed declarations with scope, U effective POM and resolved artifacts | I Apache-published stable Maven 3 binary versions | I literal wrapper and SDKMAN! pins and simple local Enforcer rules, U inherited rules and activation | I | U |
| Rust · WI-023 | I normal, build and dev declarations, simple caret or exact rules and lock evidence | I stable compiler by observed Windows host | I minimum and pin, U component availability | I | U |
| Go · WI-024 | I require, indirect, exclude, replace, go.sum and vendor listings, U graph resolution | I Windows stable by architecture | I module or workspace minimum, fixed policy and possible switching | I | U |
| C/C++ · WI-025 | P vcpkg manifests and local status | P LLVM, U VS and MSYS2 servicing | P toolset rules, U ABI guarantees | P | U |
| Dart · WI-026 | I declarations, shared lock and local package mappings | I latest standalone Windows stable archive by architecture | I shared SDK constraints, U bundle upgrades | I | U |
| Flutter · WI-027 | I shared pub declarations, lock and mappings | I Windows x64 stable archive | I framework and paired Dart constraints | I | U |
| PHP · WI-028 | P extension requirements and ini hints | P supported Windows builds | P branch and platform rules | P | U |
| Composer · WI-029 | P declarations, lock and installed metadata | P stable PHAR releases | P CLI, API and PHP requirements | P | U |

Planned checks cover tool releases. New package feeds and full dependency solvers are outside these items. Existing package queries require approved public names. Online checks default off. Locks record selections, and local metadata supplies separate observations. Impact uses fresh project links and evaluates each owner's rule independently. Unknowns remain visible.

All project dependency updates remain advisory. [Debug WinGet simulation](tests/UpdateExecution.md) exercises preview, confirmation, fake execution, verification and SQLite history. Real execution remains disabled pending separately authorized disposable Windows validation. No provider here grants update ownership.

Dart checks [pub workspace](https://dart.dev/tools/pub/workspaces) membership from scanned manifests and compares [exact, caret and intersected bounds](https://dart.dev/tools/pub/versioning) on stable SDKs. YAML support is limited to literal data. Shared locks show selections. Only safe relative mappings with matching inspected local package metadata can show observed versions. The [archive](https://dart.dev/get-dart/archive) check verifies the latest stable Windows artifact by metadata. It cannot establish older compatible releases. Flutter-owned SDKs receive no standalone proposal. See [Dart review checks](tests/Dart.md).

Flutter reads existing metadata only. An exact [FVM selection](https://fvm.app/documentation/getting-started/configuration) narrows inferred matches independently of global PATH. Mutable channels, flavors and inconsistent metadata remain uncertain. [Flutter upper bounds](https://dart.dev/tools/pub/pubspec#flutter-sdk-constraints) can exclude a release for root language versions from 3.9. Earlier or unknown language versions yield uncertainty when exceeding the bound. Advisory comparisons require a matching installed revision and Dart pair in the [Windows archive](https://docs.flutter.dev/install/archive). See [Flutter review checks](tests/Flutter.md).

Rust follows [rustup selection rules](https://rust-lang.github.io/rustup/overrides.html) within the scanned boundary. A directory override wins a tie. Links require an observed compiler and Cargo pair with reliable compiler metadata. CLI overrides and component availability remain unverified. The [Cargo workspace](https://doc.rust-lang.org/cargo/reference/workspaces.html) reader supports literal paths and whole-segment wildcards. Git, path, target-specific and private registry dependencies remain unresolved. The [stable feed](https://static.rust-lang.org/dist/channel-rust-stable.toml) supplies one proposal per supported host. Dated toolchains have no upgrade proposal. See [Rust review checks](tests/Rust.md).

Go reads local metadata without starting any Go command. The [toolchain rules](https://go.dev/doc/toolchain) apply to the nearest scanned workspace or a known explicit workspace that lists the module. `GOWORK=off` restores module rules. Switches require an observed versioned launcher and matching SDK. Activation, downloads, package installation and build compatibility remain unverified. [Release checks](https://go.dev/dl/?mode=json) use only published stable Windows builds in the current feed. See the [Go review checks](tests/Go.md).

Maven release checks use the current Apache download page. An older wrapper pin can have an unknown compatible release when the page omits it. An observed wrapper-cache distribution is evidence by version, with wrapper activation unverified. Projects show compiler output and requested toolchains separately from Windows `JAVA_HOME` and PATH evidence. See the [Maven review checks](tests/Maven.md).

Gradle uses the [2026-12-26 compatibility table](https://docs.gradle.org/current/userguide/compatibility.html) through Gradle 9.9.x. JVM rows cover Java 8–27 for running and documented Java 15–27 toolchain minima. An exact cache match is inferred. Actual activation, custom distributions, computed expressions and catalog aliases remain unresolved. The [current release feed](https://services.gradle.org/versions/current) cannot identify older compatible releases. Changing a wrapper pin requires a manual edit even when the proposed release is cached. See the [Gradle review checks](tests/Gradle.md).
