namespace AgniWatch.Reader;

internal static class Explain
{
    public static (string Often, string Do) Of(EventKind kind) => kind.Number switch
    {
        100 or 102 or 200 or 904 => ("normal", "Nothing."),
        101 => ("a mistake in the settings or in the program", "Read the detail, repair it, start again."),
        103 => ("a crash, a program ended by force, or a computer that lost power", "Find out why it ended."),
        104 or 611 or 621 => ("normal", "Nothing."),
        105 => ("a mistake inside the web library, or too little memory", "Send the detail to the people who make the library."),
        610 => ("many visitors, a slow part of your program, or a flood", "Look at agniwatch now and agniwatch slow."),
        620 => ("the program hangs, its copies crash, or the memory is short", "Look at agniwatch now. Restart the website if it does not recover by itself."),
        201 => ("the visitor closed the page or lost the connection", "Nothing, unless it happens often. Then the website may be slow."),
        300 => ("somebody testing the door, or an unusual program", "Nothing: it was refused. Many from one network: watch that network."),
        310 => ("somebody trying out names, or a wrong link", "Nothing: it was refused."),
        400 => ("no key or a wrong key", "Many in a short time: somebody may be guessing keys."),
        401 => ("a person tried something their role does not allow", "Ask whether the role is right. If it is, find out why they tried."),
        402 => ("a mistyped or old link, or somebody looking for hidden pages", "Many in a short time: somebody is looking for a way in."),
        410 => ("somebody found a hidden trap key and tried to use it", "Find out where that trap key was hidden, check who could reach it, and remove the trap when done."),
        500 => ("a mistake in the page or program that sent the data", "Check the program that sends to this address."),
        600 => ("too many or too large requests, or a very slow visitor", "One network only: maybe an attack. Many visitors: the limit may be too small."),
        700 => ("another website tried to use a visitor's browser", "Nothing: it was refused. If it is your own second website, tell the developer."),
        800 => ("another program on this computer tried the private connection", "Take it seriously. Find out which programs run on this computer."),
        801 => ("a part of the program crashed and was started again", "Tell the developer, with the time."),
        900 => ("a mistake inside the program", "Tell the developer, with the request number."),
        901 or 903 or 906 or 907 => ("too little disk space, or missing rights for the log folder", "Look after the disk and the log folder now. Changes stop while the log cannot be written."),
        908 => ("somebody removed the newest log file, or the website stopped at an unlucky moment", "Take it seriously. Find out who may write in the log folder."),
        902 => ("the computer or the website stopped suddenly", "Find out why it stopped."),
        905 => ("the time for keeping these files was over", "Nothing."),
        1000 => ("somebody used agniwatch to look at people", "Nothing, if you know who it was."),
        1020 => ("normal", "Nothing."),
        1021 => ("a .NET security update came out after this website was built", "Install the new .NET SDK, run agniweb build again, and copy the files again."),
        1022 => ("no network, or Microsoft's list could not be read", "Run agniwatch dotnet later when the network works."),
        1010 => ("the watcher found a problem", "Run agniwatch alarms and follow the advice."),
        1011 => ("a problem became worse", "Run agniwatch alarms and act on the advice now."),
        1012 => ("a problem has ended", "Run agniwatch alarms to see what cleared."),
        1013 => ("a problem is still present", "Run agniwatch alarms to see its latest count."),
        1100 => ("somebody set an emergency switch or a saved setting was removed", "Run agniweb switch to see the settings."),
        1101 => ("the emergency switch file is damaged or cannot be read safely", "Repair switches/switches.json in the website's log folder. Removing it turns every switch off, also all blocks."),
        1102 => ("somebody tried to make a change while the website was read-only", "Check the switches with agniweb switch before trying again."),
        1103 => ("a blocked person tried to use the website", "Check the switches with agniweb switch before letting the person back in."),
        1104 => ("a request came from a blocked network", "Check the switches with agniweb switch before letting the network back in."),
        1105 => ("a request needed sign-in while keys were off", "Check the switches with agniweb switch before turning keys back on."),
        1106 => ("the website can read the emergency switches again", "Run agniweb switch to see the settings."),
        1200 => ("the owner ran agniweb attack", "Read the private report in logs/attack."),
        1300 => ("the HTTPS certificate is near or past its expiry date", "Renew the certificate and check that the website has loaded it."),
        1301 => ("the replacement certificate or its key could not be used", "Check that the certificate is valid and its key matches."),
        1302 => ("the website accepted the certificate", "Run agniwatch alarms to see if renewal is still needed."),
        1400 => ("a reviewer confirmed the exact change on the separate approval site", "Match the proposal and policy references. A second person may still be required."),
        1303 => ("the website loaded a valid certificate", "Nothing."),
        _ => ("written by a newer version, or changed by hand", "Use the agniwatch that belongs to your website."),
    };

    public static bool IsRefusal(EventKind kind) => kind.Number is 300 or 310 or 400 or 401 or 402 or 410 or 500 or 600 or 700 or 1102 or 1103 or 1104 or 1105;

    public static bool IsAlarm(EventKind kind) => kind.Weight == Weight.Alarm;
}
