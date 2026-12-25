using Agni.Diagnostics;
using Agni.Runtime;

namespace Agni.Semantics;

internal static class ServedParts
{
    public static void Check((CheckedFile File, CheckedRoute Route)[] routes, IEnumerable<CheckedFile> files, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        if (files.Select(static file => file.Serve).OfType<ServeCall>().FirstOrDefault() is not { } serve)
        {
            return;
        }

        foreach ((CheckedFile file, CheckedRoute route) in routes)
        {
            foreach (RouteInput input in route.Inputs.Where(static input => input.Source == WebInputSource.Service && input.Key != FileFunctions.FilesKey))
            {
                bool given = input.Key == WebSiteNames.SettingsKey ? serve.Settings is not null : serve.GivesDatabase;
                if (!given)
                {
                    string call = input.Key == WebSiteNames.SettingsKey
                        ? serve.GivesDatabase ? "serve(db, settings)" : "serve(settings)"
                        : serve.Settings is null ? "serve(db)" : "serve(db, settings)";
                    found[file].Add(new Diagnostic(WebSiteCodes.RoutePartNotServed.Code, Severity.Error,
                        $"'{route.Function.Name}' asks for '{input.Parameter.Name}' ({input.ValueType}), but 'serve' is not given it. Call {call} in main, or take the parameter away.",
                        new Agni.Diagnostics.SourceLocation(file.Tree.File, input.Parameter.NameSpan), null, null));
                }
            }
        }
    }
}
