using Agni.TestRunner;

return await TestHost.RunFromMainAsync(args, typeof(Program).Assembly, repositoryRoot: null).ConfigureAwait(false);
