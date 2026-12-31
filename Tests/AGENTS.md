# Test Project Guidelines

These instructions apply to work under `Tests/*`.

## Test Projects

A test's kind decides its project.

| Project | Holds |
| --- | --- |
| `NTComponents.Charts.Tests` | Unit, bUnit, and golden-image tests, on net10.0 and net11.0. Its `wwwroot/` holds the JavaScript tests |
| `NTComponents.Charts.PropertyTests` | CsCheck property and model-based tests. Create it with the first property test (see "Property And Fuzz Testing") |
| `NTComponents.Charts.FuzzTests` | SharpFuzz targets. Create it only when the library first parses outside bytes |
| `NTComponents.Charts.Benchmarks` | BenchmarkDotNet benchmarks, not tests |
| `AotCompatibility.TestApp` | The WebAssembly AOT and trimming validation host. A published app, not a test project |

- No production package references a test package.

## Frameworks & Libraries

Use a library when the test needs its capability. Do not introduce mocks, generated data, or helpers when direct setup is clearer.

- **Runner:** `xUnit.v3` on Microsoft Testing Platform, which `global.json` selects.
- **Blazor components:** `bUnit`. `ChartTestBase` stubs the JavaScript module and the Skia views, renders charts, and paints frames.
- **Assertions:** `AwesomeAssertions`.
- **Property tests:** `CsCheck`, called inside ordinary xUnit tests.
- **Coverage-guided fuzzing:** `SharpFuzz` with the libFuzzer engine.
- **Doubles and test data:** the tests use small hand-written stubs, such as `RecordingSeries`, and explicit data. Add `NSubstitute` or `AutoFixture` only when a test needs its capability.

## Property And Fuzz Testing

Whenever you write tests, look for a property check to add, and add it where it makes sense: wherever a rule holds over a range of inputs, not only for the examples. That covers an invariant, a round trip, agreement with a simpler exact reference, and "any input gives a finite result". Skip it when no rule can be stated beyond the examples. A property that only repeats the example tests with random values, or recomputes the result the way the implementation does, proves nothing more.

Property and fuzz tests follow Test Style & Quality like every other test: each tests one isolated piece of code and proves a stated claim about it.

### Property tests (CsCheck), in `NTComponents.Charts.PropertyTests`

Good candidates in this library:

- **Scaling:** `ScaleXInverse` undoes `ScaleX`, and `ScaleYInverse` undoes `ScaleY`, within a stated tolerance, for linear and logarithmic axes. Scaling keeps the order of values.
- **Axis ranges and ticks:** the range contains every visible value, and ticks are strictly increasing, inside the range, and labeled once each.
- **Layout:** treemap rectangles stay inside the plot area and do not overlap, pie slices sum to a full turn, and bars and legend items stay inside their area.
- **Hit testing:** a point drawn for a data item hits that item.
- **Fast paths and caches:** an optimized path (`ScaleXFast`, downsampling, a cached range) agrees with the plain calculation.
- **Browser input:** any mouse, wheel, or viewport values passed to the `[JSInvokable]` methods, including zero, negative, and very large ones, leave the view range finite and ordered.

Rules for writing them:

- Build generators from `Gen` that produce only inputs satisfying the rule's preconditions, such as positive values for a logarithmic axis. Do not filter heavily after generating, because CsCheck then gives up before reaching the case that fails.
- Make the interesting cases likely: empty and single-point data, equal values, negative values, values of very different size, and tiny or zero-sized plot areas.
- State the tolerance of a floating-point claim from the scale of its inputs. A fixed tolerance is wrong for both very large and very small values.
- Assert inside the `Sample` callback with AwesomeAssertions, so a failure shrinks to a minimal input.
- CsCheck runs the callback on several threads at once. Share only immutable data with it, and create anything mutable, such as a `BunitContext`, a chart, or a Skia object, inside the callback for each input. Dispose what you create.
- Prefer the plain calculation to rendering a chart. Render inside a property only when the claim is about the rendered result, and never compare golden images there.
- Use `SampleModelBased` against a small in-test model for interaction state such as zoom, pan, and drill-down.
- Keep CsCheck's default iteration count, so the suite stays fast. Lower it (`iter:`) only for a property that must render.
- When CsCheck reports a failing seed, fix the bug and keep the seed as a regression case in the same test (the `seed:` parameter), with a comment naming the bug.

The first property test also creates the project: an xUnit project like `NTComponents.Charts.Tests` that references `CsCheck`, added to `NTComponents.Charts.slnx` and to the `dotnet-test` job in `.github/workflows/build-template.yml`, so it runs on every pull request.

### Fuzz targets (SharpFuzz), in `NTComponents.Charts.FuzzTests`

- Every path in our code that parses text or bytes from outside the process needs a target. There is none today: chart data arrives as typed objects, and the browser sends typed event values, which property tests cover. Importing data, reading stored chart state, or parsing user-written formats or colors would be the first.
- A target asserts that the code returns a result or fails in the one documented way. Any other exception, hang, or crash is a finding.
- Fuzz our code, not the libraries it calls. SkiaSharp, its color and font parsers, and other dependencies are not targets of their own.
- Run fuzzing on a schedule, not on pull requests. Follow the NTComponents repository's setup when adding the first target: `Tests/NTComponents.FuzzTests`, `Tests/fuzz.cs`, and `.github/workflows/fuzz.yml`.
- Every crash input becomes a regression test in `NTComponents.Charts.Tests` before the fix lands.

## Test Style & Quality

- Follow Arrange, Act, Assert, with a comment for each phase.
- Each test tests one isolated piece of code and proves something about it: it states the claim it checks, asserts that claim exactly, and fails when the code breaks it. A test that would pass whatever the code does proves nothing; fix it or remove it.
- When a test's power is in doubt, especially with generated inputs, break the code once (a mutation) and confirm the test fails.
- Each test has one reason to fail. Several assertions are fine when they jointly prove the same observable outcome.
- Keep each test readable on its own: its Arrange, Act, and Assert show what is set up, what is called, and what is checked. Repeated setup is fine; do not extract a helper only to remove repetition.
- Extract a helper only for machinery the test does not care about the details of, such as chart rendering. Name it for exactly what it does, pass in every value the test depends on, keep the Act call in the test, and return what the test asserts on instead of asserting inside the helper.
- Name test methods `[State]_[ExpectedBehavior]`, for example `AfterZoom_KeepsTheRangeInsideTheData`.
- Verify observable behavior, not implementation details.

### Replacing Example Tests

- After adding a property, look for example tests it makes redundant. Delete one only when every bug it catches is also caught by a test that stays: break the code the examples cover in several ways, and compare which tests fail for each.
- Keep an example that pins something the property does not state, such as an exact value, a message, or a callback, and one simple example of the main case.
- When a property finds a bug that the change does not fix, state the claim in a property with `Skip = "Bug: ..."`, naming a concrete input and its wrong result. A skipped property replaces nothing.

### Isolation

- Every test passes alone, in any order, and in parallel with the others. Arrange every prerequisite within the test or its setup.
- Restore process-wide state (environment variables, culture, static caches) in guaranteed teardown or `finally` blocks. Labels depend on the current culture, so set it when a test asserts formatted text.
- Do not use test ordering or blanket serialization to hide dependencies. Keep xUnit collection parallelism enabled.
- Dispose charts, surfaces, images, and other Skia objects the test creates.
- Never assert on the wall clock. Drive animation and motion with explicit times.

## File Organization

1. Put a test file in the folder that matches the production file's folder (`Core/`, `Core/Axes/`, `Series/`). Add a folder for the class when it needs several test files, as `Core/NTChart/` does.
2. Create a separate file for each method, behavior, or component surface when that improves navigation. Keep small, cohesive surfaces together.
3. End new file names with the test's kind, and class names with the matching suffix: `[Subject].Tests.cs` and `_Tests`, `[Subject].PropertyTests.cs` and `_PropertyTests`, `[Subject].FuzzTests.cs` and `_FuzzTests`.

## Component And Rendering Tests

- Every new or meaningfully changed observable chart behavior has a test.
- Prefer assertions on geometry, ranges, hit results, accessible text, roles, labels, and callback effects over markup details or pixels.
- Use a golden image only when the claim is how the chart looks. Each operating system has its own goldens; the root `AGENTS.md` explains how to regenerate them. Never update a golden to make a failure pass without looking at the difference.
- When chart structure or usage is unclear, read the existing tests and match the local pattern before adding helpers.

## Coverage & Bug Reporting

- Target critical paths, edge cases, and error handling.
- Do not test a type that only holds data. Test the code that builds or reads it.
- Add or update tests in the same change that alters observable behavior or a contract.
- If a bug is found while writing tests, report its reproduction, impact, and likely fix. Add a regression test when it is within scope, and do not silently expand production changes beyond the requested work.

## Validation

- Unit and property tests are fast and isolated, with no external dependencies.
- Run focused filters while iterating. Before finishing, run `dotnet test --project Tests/NTComponents.Charts.Tests/NTComponents.Charts.Tests.csproj -c Release`, and the property test project once it exists.
- If a validation command cannot be run, say so in the final response.

## General Rules

- Never commit secrets or environment-specific configuration. Use environment variables or secure storage.
