using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Cli;

public static partial class ProjectFileReader
{
    private sealed record WrittenSetting(LibrarySetting Setting, TextSpan Name, TextSpan Value, int Place);

    private static LibrarySetting LibrarySettingAt(ReadState state, string key, int valueStart, int end)
    {
        string value = state.File.Text[valueStart..end];
        return value is ['"', .. var inner, '"'] ? new LibrarySetting(key, inner, IsText: true) : new LibrarySetting(key, value, IsText: false);
    }

    private static bool RefusedOutside(ReadState state, string key, int start, int keyEnd)
    {
        if (Keys.Contains(key, StringComparer.Ordinal)
            || ProjectLibrary.All.Select(library => library.CheckOutside(key)).FirstOrDefault(static found => found is not null) is not { } problem
            || DiagnosticCodes.Find(problem.Code) is not { } code)
        {
            return false;
        }

        state.Add(code, start, keyEnd, problem.Message);
        return true;
    }

    private static LibrarySection? ReadLibrary(ReadState state, bool forLibrary)
    {
        if (state.Library is not { } library)
        {
            return null;
        }

        SettingsAnswer answer = library.CheckSettings(new SettingsQuestion([.. state.LibrarySettings.Select(static written => written.Setting)], forLibrary));
        int added = 0;
        foreach (SettingProblem problem in answer.Problems.Where(static problem => problem.Place != SettingPlace.Section).OrderBy(static problem => problem.Setting))
        {
            WrittenSetting written = state.LibrarySettings[problem.Setting];
            TextSpan span = problem.Place == SettingPlace.Name ? written.Name : written.Value;
            state.Diagnostics.Insert(written.Place + added++, Problem(DiagnosticCodes.Find(problem.Code)!, state.File, span.Start, span.End, problem.Message));
        }

        foreach (SettingProblem problem in answer.Problems.Where(static problem => problem.Place == SettingPlace.Section))
        {
            state.Add(DiagnosticCodes.Find(problem.Code)!, state.LibraryHeader.Start, state.LibraryHeader.End, problem.Message);
        }

        return new LibrarySection(library.Package, answer.Values) { Packages = answer.Packages, NeedsCultures = answer.NeedsCultures };
    }
}
