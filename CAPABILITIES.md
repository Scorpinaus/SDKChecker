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
| Rust · WI-023 | P rustup and PATH | P compiler release and host | P scoped overrides | P Cargo workspaces | P channel, host and minimum |
| Go · WI-024 | P roots and versioned installs | P VERSION file | P PATH and toolchain policy | P go.mod and go.work | P minimum and preferred toolchain |
| C/C++ · WI-025 | P MSVC, LLVM, MSYS2 | P compiler and toolset | P PATH and developer shell hints | P vcxproj, CMake | P preset, toolset and target |
| Dart · WI-026 | P standalone and bundled | P SDK file and PE | P PATH and bundle owner | P pubspec and workspaces | P SDK ranges |
| Flutter · WI-027 | P roots and FVM | P cached release and revision | P PATH vs FVM | P Flutter SDK dependency | P release plus paired Dart |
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
| Rust · WI-023 | P Cargo declarations and lock | P stable manifest | P host, pin and minimum | P | U |
| Go · WI-024 | P module directives and vendor listings | P Windows stable releases | P workspace and module minimums | P | U |
| C/C++ · WI-025 | P vcpkg manifests and local status | P LLVM, U VS and MSYS2 servicing | P toolset rules, U ABI guarantees | P | U |
| Dart · WI-026 | P pub declarations, lock and mappings | P standalone archive | P workspace SDK constraints | P | U |
| Flutter · WI-027 | P shared pub evidence | P stable archive | P framework and Dart pair | P | U |
| PHP · WI-028 | P extension requirements and ini hints | P supported Windows builds | P branch and platform rules | P | U |
| Composer · WI-029 | P declarations, lock and installed metadata | P stable PHAR releases | P CLI, API and PHP requirements | P | U |

Planned checks cover tool releases. New package feeds and full dependency solvers are outside these items. Existing package queries require approved public names. Online checks default off. Locks record selections, and local metadata supplies separate observations. Impact uses fresh project links and evaluates each owner's rule independently. Unknowns remain visible.

All project dependency updates remain advisory. [Debug WinGet simulation](tests/UpdateExecution.md) exercises preview, confirmation, fake execution, verification and SQLite history. Real execution remains disabled pending separately authorized disposable Windows validation. No provider here grants update ownership.

Maven release checks use the current Apache download page. An older wrapper pin can have an unknown compatible release when the page omits it. An observed wrapper-cache distribution is evidence by version, with wrapper activation unverified. Projects show compiler output and requested toolchains separately from Windows `JAVA_HOME` and PATH evidence. See the [Maven review checks](tests/Maven.md).

Gradle uses the [2026-12-26 compatibility table](https://docs.gradle.org/current/userguide/compatibility.html) through Gradle 9.9.x. JVM rows cover Java 8–27 for running and documented Java 15–27 toolchain minima. An exact cache match is inferred. Actual activation, custom distributions, computed expressions and catalog aliases remain unresolved. The [current release feed](https://services.gradle.org/versions/current) cannot identify older compatible releases. Changing a wrapper pin requires a manual edit even when the proposed release is cached. See the [Gradle review checks](tests/Gradle.md).
