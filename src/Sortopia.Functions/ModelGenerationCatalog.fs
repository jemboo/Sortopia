namespace Sortopia.Functions

/// Expand the supported variants once for each phase, using the shared definitions.
module internal ModelGenerationCatalog =
    // Only the MaxPaths contract gained a required input. Keep the other versions unchanged.
    let current = [
        for algorithm in ModelGenerators.algorithms do
            yield algorithm, ModelGenerators.ordinaryConstructors
            yield { algorithm with Version = "1" }, ModelGenerators.rankedConstructors
            let updated = { algorithm with Version = string (int algorithm.Version + 1) }
            yield updated, [ModelGenerators.maxPathsName, ModelGenerators.maxPaths] ]

    let previous = [
        yield ModelGenerators.legacyMsufK, ModelGenerators.ordinaryConstructors
        for algorithm in ModelGenerators.algorithms do
            yield algorithm, [ModelGenerators.maxPathsName, ModelGenerators.legacyMaxPaths] ]

    let private variants registrations group create = [
        for (algorithm: encodingRecipe), constructors in registrations do
            for modelName, constructor in constructors do
                yield $"{group}.{algorithm.Name}.{modelName}", create algorithm constructor ]

    let setup registrations =
        let variants = variants registrations
        variants "sorter-model-set.uniform" ModelGenerationDefinitions.setupModels
        @ variants "sorter-eval-inputs.standard" ModelGenerationDefinitions.setupStandardInputs

    let results registrations =
        let variants = variants registrations
        variants "sorter-model-set.uniform" (ModelGenerationDefinitions.resultsModels modelPrefixMode.NoPrefix)
        @ variants "sorter-model-set.prefix" (ModelGenerationDefinitions.resultsModels modelPrefixMode.CatalogPrefix)
        @ variants "sorter-sgd-gen_inputs.standard" ModelGenerationDefinitions.resultsStandardInputs
