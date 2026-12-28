using Agni.TestRunner;

if (args is ["--sample-library-server"])
{
    Agni.Semantics.TextLibraries.TrustForTests("Agni.Drafts");
    using var connection = new Agni.LanguageServer.Connection(Console.OpenStandardInput(), Console.OpenStandardOutput());
    using var server = new Agni.LanguageServer.Server(connection);
    using var stop = new CancellationTokenSource();
    return await server.RunAsync(stop.Token).ConfigureAwait(false);
}

return await TestHost.RunFromMainAsync(args, typeof(Program).Assembly, repositoryRoot: null).ConfigureAwait(false);
