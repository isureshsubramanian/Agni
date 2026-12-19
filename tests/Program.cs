using Agni.TestRunner;

return await TestHost.RunFromMainAsync(
    args,
    typeof(Program).Assembly,
    FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)).ConfigureAwait(false);
