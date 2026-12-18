namespace Sortopia.Functions

/// Expand the supported variants once for each phase, using the shared definitions.
module internal ModelGenerationCatalog =
    let private variants algorithms group create = [
        for algorithm: simpleModelAlgorithm in algorithms do
            for modelName, constructor in ModelGenerators.constructors do
                yield $"{group}.{algorithm.Name}.{modelName}", create algorithm constructor ]

    let setup algorithms =
        let variants = variants algorithms
        variants "sorter-model-set.uniform" ModelGenerationDefinitions.setupModels
        @ variants "sorter-eval-inputs.standard" ModelGenerationDefinitions.setupStandardInputs

    let results algorithms =
        let variants = variants algorithms
        variants "sorter-model-set.uniform" (ModelGenerationDefinitions.resultsModels modelPrefixMode.NoPrefix)
        @ variants "sorter-model-set.prefix" (ModelGenerationDefinitions.resultsModels modelPrefixMode.CatalogPrefix)
        @ variants "sorter-sgd-gen_inputs.standard" ModelGenerationDefinitions.resultsStandardInputs
