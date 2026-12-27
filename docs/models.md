# Model libraries

The GeneSort model migration separates model definitions from generated networks, input datasets and serialization.

| Legacy project | Sortopia destination |
| --- | --- |
| GeneSort.Model.Sorting.V1 | `Sortopia.Models.Sorting` |
| GeneSort.Model.Sortable.V1 | `Sortopia.Models.Inputs` |
| GeneSort.Model.Sorting.Mp.V1 | `Sortopia.Models.Sorting.Serialization` |
| GeneSort.Model.Test, Model.Test.V1, Model.Mp.Test | `Sortopia.Models.Tests` |
| GeneSort.Model.Sortable.Mp.V1 | No library: the original contains only a console greeting and no DTOs. |

The model libraries are ordinary libraries, with no console entry points. The commented-out orbit generator and placeholder `Assert.True(true)` test are omitted. Test-only unfolder builders live in the tests. The mixed `Sorting.Simple.V1` and `Sorting.V1.Simple` namespaces are consolidated under `Sortopia.Models.Sorting.Simple`. Serialization depends on sorting models and permutation serialization; it does not need the sorting-dataset serialization assembly.

## Encoding and activation

A `sorterModelKind` describes encoding, activation and ordering. `Encoding` is one of `Msce`, `Mssi`, `Msrs`, `Msuf4`, `Msuf6`, or `MsufK`. `Activation` determines which suffix entries contribute to the network. Each encoding supports all four activation kinds with either index order or ranked order.

| Workspace choice | Activation kind | Stored state | Mutation |
| --- | --- | --- | --- |
| Simple | `AllActive` | No activators | Mutate the encoding |
| SimpleR | `BoundedInteger` | Maximum and signed values | Step by ±1 within bounds. Positive values enable entries |
| SimpleS | `IndependentBoolean` | One flag per entry | Flip flags independently |
| SimpleS MaxPaths | `PathThreshold` | Minimum path count | Recompute the mask after changing the encoding |

The model, generator and mutator expose `.Kind`. A mutator must match the parent's encoding, activation and ordering. Its rate or threshold can differ from the generator settings. `SorterModelKind.toString` and `fromString` use names such as `MsufK/PathThreshold` and `MsufK/PathThreshold/Ranked`. An unknown kind is rejected during decoding.

```fsharp
let encoding =
    SorterEncodingGen.makeUniform rngFactory.LcgFactory 20<channelCount> [||]
        40<stageLength> sorterEncoding.MsufK (UMX.tag true)
let policy = activationGenerator.PathThreshold 76<stagePathCount>
let generator = sorterModelGen.create encoding policy
let parent = generator.MakeSorterModelFromIndex 0<sortingGenIndex>
let enabled = parent.ActiveMask
let sorter = parent.MakeSorter None

// encodingMutator is a sorterEncodingMutator configured for MsufK.
let mutate encodingMutator =
    let mutator = sorterModelMutator.create encodingMutator (activationMutation.PathThreshold None)
    mutator.MakeSorterModelFromIndexAndMod parent 0<mutationIndex> 0<mutationMod>
```

The encoding contains the full suffix, including dormant entries. `sorterModel.create` validates the activation against the encoding and copies stored activators. `.ActiveMask` returns a copy. For MSCE, insertions start inactive before independent activation mutation, and deletions remove the corresponding activator. For path activation, the model groups MSCEs into stages again after mutation.

The MessagePack adapters retain existing model and generator tags and seeded identities. They serialize the encoding and the state needed for the selected activation. The derived path mask stays in memory and is rebuilt on load. `SorterModelMutatorDto` records both components explicitly, including whether a threshold is inherited. Model sets can contain different widths and reject duplicate model IDs.

## Ranked ordering

The Workspace generator choices `ranked`, `ranked-r`, `ranked-s` and `ranked-s-max-paths` correspond to the four rows above. For example, choose `sorter-model-set.prefix.msrs.ranked-s-max-paths` for ranked MSRS stages with a fixed prefix and path filtering.

Each `rankedSorterModel` owns a copy of one `uint64` per suffix unit. A unit is a CE for MSCE and a whole stage for the other encodings. The fixed prefix runs first. New rankers start evenly spaced from zero to `UInt64.MaxValue` in encoding order. A single entry starts at zero. Lower ranks run first and ties use the original array index.

For example, three MSRS stages with ranks `[| 40UL; 10UL; 10UL |]` run in order **1, 2, 0**. Boolean and bounded activators stay attached to those original indices. MaxPaths walks the ranked order, starting with the last prefix stage when present. For MSCE it first groups the reordered CEs into stages. The CE cutoff applies to the resulting active suffix.

```fsharp
// encodingGen and encodingMutator use the same encoding.
let generator = sorterModelGen.createRanked encodingGen (activationGenerator.IndependentBoolean 0.8)
let parent = generator.MakeSorterModelFromIndex 0<sortingGenIndex>
let mutator =
    sorterModelMutator.withRanker (sorterModelMutator.independent encodingMutator 0.02) 0.1
let child = mutator.MakeSorterModelFromIndexAndMod parent 0<mutationIndex> 0<mutationMod>
let ranks = child.Ranking.Value.Ranker
let order = child.Ranking.Value.Order
```

Use `sorterModel.ranked encoding ranks` for an all-active model, or `sorterModel.withRanker model ranks` to keep an existing activation policy. The ranker length must match the number of encoding units. The model ID incorporates the encoding ID and every rank in original index order, including inactive entries. Two rankers can give the same CE sequence and still have different model IDs. For deterministic replay by seed, pass the encoding ID from `MakeEncodingId` or `SorterEncodingModel.getId model.Encoding` to `MakeSorterModelFromId`. The ranked model ID identifies the finished model.

In `sorter-sgd.toroidal`, `RankerMutationRate` is a probability per rank entry. The default is `0.01`. A selected entry flips exactly one of its 64 bits, uniformly at random. A flip can leave the ordering unchanged. Set the rate to zero to preserve existing ranks. MSCE insertions get a fresh seeded rank, and deletions remove the rank with its CE. Mutation also covers inactive entries.

Input models retain full binary datasets, permutation orbits, merge inputs and prefix-reduced inputs, including their original supported scalar/SIMD formats and partitioning entry point. The prefix-input model returns its reduced dataset directly in Boolean or BitVector512 form. Unsupported format combinations remain explicit failures; this migration does not add a sortable-model DTO contract.

## Configurable generation

The [provisional stage-length functions](stage-lengths.md) provide 50%, 90%, and 99% whole-network success targets with a prefix-aware suffix budget. They consolidate the GeneSort probability references and Sortopia's existing 99% defaults, with explicit provenance and generator-width support information.

Each generator module in `Sortopia.Models.Sorting.Simple` has its own typed initializer, shared by SGD and non-UI callers. All take an RNG factory, channel count, fixed prefix, and suffix stage length, followed by the options specific to that model:

- `MsceRandGen.create`: an `excludeSelfCe` flag.
- `MssiRandGen.create`: no additional probability settings.
- `MsrsRandGen.create`: one `opsGenRates` value for Ortho, Para, and SelfReflection probabilities.
- `Msuf4RandGen.create`: an `opsGenRates` seed and an `opsGenRates list` for the unfolding levels.
- `Msuf6RandGen.create`: a `seed6GenRates` seed (Ortho 1–2, Para 1–4, SelfReflection) and an `opsGenRates list` for the unfolding levels.
- `MsufKRandGen.create` takes two `opsGenRates` distributions, one for the MSRS seed and one shared by all unfolding steps.

Each initializer returns its concrete generator type. A single probability configuration is reused unchanged in every suffix stage. UF4 and UF6 keep separate controls for each unfolding level *within* a stage; their `unfoldingWidths` functions describe those levels in generation order. For example, UF6 at width 24 needs levels 6 → 12 and 12 → 24, regardless of the number of stages.

Use `opsGenRates.create` and `seed6GenRates.create` for normalized probabilities. For relative weights, `OpsGenerationProbabilities.fromWeights ortho para selfReflection` and `Seed6GenerationProbabilities.fromWeights ortho1 ortho2 para1 para2 para3 para4 selfReflection` normalize named modes independently for each distribution. Zero excludes a mode. Weights must be finite and nonnegative, with at least one positive value; finite weights whose sum would overflow are supported. The initializers validate typed probability values, unfolding-level counts, channel counts, prefixes, positive suffix stage lengths, and suffix-size overflow before generation.

For example, this generates UF6 suffixes with Para 4 seeds, an entirely para first unfolding, and an entirely ortho second unfolding:

```fsharp
let seed = seed6GenRates.create(0., 0., 0., 0., 0., 1., 0.)
let firstUnfolding = opsGenRates.create(0., 1., 0.)
let secondUnfolding = opsGenRates.create(1., 0., 0.)
let generator =
    Msuf6RandGen.create rngFactory.SmxFactory 24<channelCount> [||]
        5<stageLength> seed [firstUnfolding; secondUnfolding]
let model = generator.MakeSorterModelFromIndex (UMX.tag 0)
```

All five stages use that same seed and pair of unfolding distributions. `SorterEncodingGen.makeUniform` supplies equal weights. Use `sorterModelGen.bounded encoding aMax aInitial` to initialize every entry to the same value. `aMax` must be nonnegative and `aInitial` must be within `[-aMax, aMax]`. Both values participate in the generator ID. Use `sorterModelGen.independent encoding probability` to sample a Boolean flag per entry.

SGD's `SimpleGenerationSettings` uses typed OPS and six-channel seed editors, preserves existing unfolding controls when width changes, and calls the appropriate model-specific initializer. Weight normalization lives in the model library. Its sliders, RNG labels, prefix picker, seeded replay, and sampling snapshots retain their existing behavior. Invalid weights or RNG selections disable sampling. The UI explicitly labels the controls as weights shared by every stage.

## MSUF_K

Choose `sorter-model-set.prefix.msuf_k.simple` for a catalog prefix or
`sorter-model-set.uniform.msuf_k.simple` for an unprefixed model. Both also support
`simple-r`, `simple-s`, and `simple-s-max-paths`. Use Simple for SGD.

For each stage Sortopia finds the smallest even seed width of at least four
that can double to the requested channel count. It pairs the seed channels
using MSRS, then applies the MSUF4 unfolding operation once per doubling.
The generation preview shows the seed width and step count.

| Channels | MSRS seed width (2k) | k | Steps (p) |
| ---: | ---: | ---: | ---: |
| 16 | 4 | 2 | 2 |
| 18 | 18 | 9 | 0 |
| 20 | 10 | 5 | 1 |
| 24 | 6 | 3 | 2 |

Each row is an independent group of relative weights. All twelve parameters
support defaults and sweeps. Each value must be finite and nonnegative, and
at least one value in each row must be positive for every sweep combination.

| Operation | Level | Ortho | Para | Self symmetry |
| --- | --- | --- | --- | --- |
| Generation | MSRS seed | `SeedOrthoGenRate` | `SeedParaGenRate` | `SeedSelfSymGenRate` |
| Generation | Unfolding | `OrthoGenRate` | `ParaGenRate` | `SelfSymGenRate` |
| Mutation | MSRS seed | `SeedOrthoRate` | `SeedParaRate` | `SeedSelfSymRate` |
| Mutation | Unfolding | `OrthoRate` | `ParaRate` | `SelfSymRate` |

For example, seed generation weights of `1, 0, 3` select Ortho 25% of the time
and self symmetry 75% of the time. Unfolding weights of `0, 1, 0` always select
Para. Every unfolding step uses the same unfolding group.

In standard, pool-seeded and toroidal SGD, `SeedModificationRate` controls the
probability of attempting a mutation on each MSRS seed. V1 uses `ModificationRate`
for every unfolding decision. With multiple steps, V2 interpolates the attempt
probability from `SeedModificationRate` to `ModificationRate`. With one step both
variants use `ModificationRate` for that step. Only the seed can mutate at zero
steps. The fixed prefix stays intact.

Sealed projects using the original MSUF_K functions retain their `StageWeights`
seed settings and use the same mutation weights for both levels. The
[stage budget](stage-lengths.md) uses the MSRS estimate at the final width
until MSUF_K measurements are available.

### Compact 20-channel MSUF_K stages

At 20 channels each suffix stage uses two bytes in memory and in new model
and checkpoint payloads. The first byte indexes the 81 complete
reflection-symmetric 10-channel seed permutations in lexicographic order.
The second byte encodes the five unfolding decisions as a base-three integer
from 0 through 242, with the first decision in the least significant position.
Ortho, Para and SelfRefl have values 0, 1 and 2.

Sortopia computes all 19,683 expansions once on first use and shares the
immutable table across workers. Each entry contains ten comparators in the
original order. Two different encodings can produce the same comparators.
Keeping both codes preserves the seed and unfolding choices for later mutation,
including those beyond the current CE cutoff. The table itself is never saved.

For MaxPaths, a second shared table records which of the 190 possible
non-self CEs each packed stage contains. With a complete candidate stage
and a preceding stage containing `m` non-self CEs, the path count is
`40 + 4m − 4s`, where `s` counts the CEs shared by both stages.
This also handles a partial final prefix stage. For two complete stages
the formula reduces to `80 − 4s`.

Mutation still rechecks the entire suffix, including inactive stages.
When building the sorter for evaluation, SimpleS copies only the active
MSUF_K comparators up to the requested suffix limit. A limit can end
partway through a stage and always leaves the fixed prefix intact.

The updated reader loads earlier expanded models and checkpoints directly.
New compact files require an updated reader. Other MSUF_K widths keep the
expanded representation. No configuration or parameter changes are required.

## Selecting suffix stages by path count

In the Workspace, select a function ending in `.simple-s-max-paths` and set `MinPathCount` to an integer from zero through `Stage.getMaxPairPathCount` for the model width. For 20 channels the maximum is 80. To accept stage pairs with at least 76 paths, use the following constructors.

```fsharp
let generator = sorterModelGen.createWithMinPathCount baseGenerator 76<stagePathCount>
let selected = sorterModel.createWithMinPathCount model 76<stagePathCount>
```

All prefix stages stay active. The last prefix stage is the starting point for `Stage.getPathCount`. Each suffix stage becomes active when its path count with the last active stage meets or exceeds the threshold. If the first suffix stage falls short, the next candidate is still compared with the last prefix stage. If none qualify, the sorter contains only the prefix. Without a prefix, the first suffix stage is always active. The `createWithMaxPaths` constructors use the exact maximum and preserve the original generator identity at that setting.

The prefix and the MSCE suffix are grouped separately in source order with `stageSequence.createFromCes`. All CEs in an MSCE suffix group receive the same Boolean activator. The other models use one activator per native suffix stage. The returned model retains the original suffix and exposes the derived selection through `ActiveMask`.

Use `sorterModelMutator.inheritPaths` to inherit the parent's `MinPathCount` or `sorterModelMutator.createWithMinPathCount` to override it for new mutants. The effective threshold participates in the child's identity. The parent retains its own threshold and active stages. The independent flip policy only applies to `.simple-s` models.

## Fixed prefixes

Each concrete simple model (`msce`, `mssi`, `msrs`, `msuf4`, `msuf6`, `msuf_k`) and generator owns a `prefix: ce array`. Constructors take it immediately after the channel count, for example `msce.create id channelCount prefix ceCodes` and `SorterEncodingGen.makeUniform rng channelCount prefix stages modelType excludeSelfCe`. Empty prefixes are allowed; null arrays and endpoints outside the model width are rejected. Inputs and exposed `Prefix` arrays are copied. Prefix contents participate in model and generator equality. Models and generators expose the underlying prefix without storing another copy.

`MakeSorter maxCeLength` expands the active suffix, limits its CE count, and prepends the complete fixed prefix. The prefix is never truncated or filtered by activators. `None` takes the whole suffix, `Some 0` returns the prefix alone, and negative limits are rejected. Model `CeLength`, `StageLength`, and underlying entry counts continue to describe the suffix representation; they are not complete-network property evaluations.

The shared model modules and `SorterModel` expose `makeSorter`; model sets expose `makeSorterSet`. These always include each model's prefix. For example, `SorterModel.makeSorter model (Some 10<ceLength>)` returns the complete prefix followed by at most ten active suffix CEs. Every mutation path inherits the parent's prefix unchanged, including insertion/deletion and activated-model mutations. Mutators do not have their own prefix configuration.

`SorterSetEval` evaluates the active suffix against inputs already prepared with the prefix. `MakeEvaluationSuffix` computes the same sorter ID as `MakeSorter` and omits the prefix CEs. The evaluation retains the prefix with usage markers of `-1`. Interactive network checks use the complete sorter on ordinary inputs.

Compute complete-sorter properties, fingerprints, and stage depth from the combined CE sequence. `RandomNetwork.toStages` always places the prefix stages before the suffix's native stages. It preserves those suffix boundaries, including empty stages, without merging stages across the prefix/suffix boundary. Search then compacts the combined network for scoring, keeps all fixed-prefix CEs even when unused, and removes only unused suffix CEs.

Sampling and Evolution expose a prefix selector with `None` and the catalog entries for the current channel count. Sampling snapshots the selection into its generator. Evolution inherits the sampled prefix; changing it between runs retains the suffix, derives a new model ID through `SorterModel.withPrefix`, reevaluates the parent, and resets the generation count. Cancellation retains the previous parent and selection. Mutation itself continues to inherit the prefix unchanged.

Both pages prepare one ordinary binary input set per run with the shared `NetworkCheck` evaluator and reuse it for each complete sorter returned by `makeSorter`. It caches inputs by width and requested sample coverage, without tracking a prefix or extracting a suffix. Exhaustive runs evaluate every original input; sampled runs retain every requested draw, including duplicates. Both scalar and SIMD checks measure every CE, including the model's prefix. `NetworkSearch` separately marks the model's fixed-prefix CEs for display and compaction. These pages request `includeCounterexample: false`; one-off checks can retain the first failing original input using the same evaluator. Preparation and evaluation support cancellation, and prepared inputs reject a mismatched width or requested sample coverage while allowing different model prefixes.

Display networks are constructed from `MakeSorter`; full-network compaction supplies stage counts, CE counts, and fingerprints. Usage and fixed-prefix markers are remapped when independent CEs change order, so used-CE and compact views retain the prefix even where its swap count is zero. Self-inverse model expansion treats fixed points as idle channels, including odd channel counts.

## Corrections

- All five sorting model array containers copy their input arrays and return copies. Unfolder steps and Uf4/Uf6 step arrays also own their contents, so nested changes cannot mutate a model through its dependencies.
- Uf4/Uf6 equality now includes the unfolder steps, matching the existing content-based hash code.
- `msasPfx.Equals(obj)` compares the correct type. Prefix construction rejects unavailable catalog entries.
- Merge-input equality and hashing include width, dimension, suffix and library variant. Its component sorter key uses the segment width, and `CeArray` expands that component over all segments.
- Merge dimensions are checked before division. Orbit limits must be positive. Full-input generation rejects a width different from its model. Self-inverse permutation entries must match the model width. CE generation rejects excluding self-comparisons at width one. Rank-swap generators require a positive stage length. Model sets reject negative CE limits and duplicate IDs.


## IDs and saved data

Affected generator and mutator identities now serialize the actual rate records using `IStableSerializable`; they no longer use process-local `GetHashCode()` values as persistent identity. Every simple mutator ID includes its variant. The affected discriminators have the form `Sortopia.Models.Sorting/<type>/v1`.

Simple generator IDs now use `Sortopia.Models.Sorting/<type>/v2` and include the prefix length followed by its ordered canonical CE codes. This changes generator IDs even for empty prefixes. Index-generated model IDs and their random streams consequently change too. Generation from an explicitly supplied model ID still seeds the suffix from that supplied ID. Generator DTOs recompute the current ID from their configuration, including DTOs that carry an older saved generator ID.

Materialized sorter IDs use `Sortopia.Models.Sorting/materializedSorter/v1`, the source model ID, width, prefix, form, and actual limited suffix. Full and suffix forms with nonempty prefixes have distinct IDs; limits producing identical suffixes produce identical IDs, and empty-prefix forms have the same ID. These IDs are no longer casts of model IDs. Keep the source model association when joining evaluation and full-sorter property results; do not cast a materialized sorter ID back to a model ID.

This deliberately changes the derived IDs and therefore random sequences for affected generators and mutators. Replaying a legacy configuration in Sortopia is deterministic within Sortopia but is not a promise of the same legacy random stream. Stored concrete model IDs are retained by DTO conversion. Do not resume a GeneSort evolutionary run across this boundary without an explicit history migration.

Existing DTO record fields, model union case order and numeric model-set keys are retained. Use `fromDomain`, `MessagePackSetup.serialize`, `MessagePackSetup.deserialize<...>` and `toDomain`; conversion invokes the domain constructors. No global serializer configuration is needed. Some malformed legacy data accepted by the old constructors is now rejected. Byte-for-byte compatibility of every legacy model payload has not been certified; FileDb migration remains the place to validate real saved projects.

Model and generator DTOs add `prefixCeCodes: int array`. Missing legacy fields decode as an empty prefix; populated fields are decoded and validated by the domain constructors. This does not couple sortable datasets with CE arrays or introduce a new dataset DTO. Regression tests cover reading the preceding CE model/generator record shapes, prefix round trips for all five families and activated wrappers, and scalar/SIMD presorted evaluation equivalence.

## Verification

The consolidated suite retains the 110 substantive model tests and adds regressions for array ownership, nested unfolder equality, rate-content identity, mutator variants, shared-serializer round-trips, input-model equality, merge expansion, invalid shapes and duplicate IDs. An old serialization fixture used a four-channel permutation in a sixteen-channel model; it now uses a consistent width. A mutation test now checks for changes over a deterministic sample rather than assuming every random mutation changes its input.

Run the solution's normal build and test commands from the repository root. On hosts where the `dotnet test` named-pipe handshake is unavailable, each built test executable can also be run directly, for example:

```powershell
dotnet tests/Sortopia.Models.Tests/bin/Release/net10.0/Sortopia.Models.Tests.dll --progress off
```
