using System.Text.RegularExpressions;

namespace Orchestrator.Core.Tools;

/// <summary>Recognizes steps that destroy something for good, spend money or reach other people. Everything else runs without a question.
/// The list follows what Claude Code's auto mode refuses; for Claude's own commands Claude Code decides by itself. It only reads the text, so it is a reminder for the user and not a wall: a script can do more than its name says.</summary>
public static partial class Danger
{
    /// <summary>True for deleting the whole project, a drive, the user's folder or something else outside the project. This is always asked.</summary>
    public static bool Critical(string command, string root) => Delete().Matches(command).Any(m => Wide(m.Groups["what"].Value, root));

    /// <summary>Why a command line is dangerous, or null when it is not.</summary>
    public static string? Of(string? command, string root)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        if (System().IsMatch(command)) return I18n.T("bilgisayarın diskini ya da ayarlarını değiştirme");
        if (Git().IsMatch(command)) return I18n.T("git geçmişini, adresini ya da kaydedilmemiş işi değiştirme");
        if (Service().IsMatch(command) || Client().IsMatch(command) && Sql().IsMatch(command)) return I18n.T("veri ya da hizmet silme");
        if (Release().IsMatch(command)) return I18n.T("herkese açık yayınlama");
        if (Fetched().IsMatch(command)) return I18n.T("internetten gelen bir betiği doğrudan çalıştırma");
        return Critical(command, root) ? I18n.T("toplu silme") : null;
    }

    /// <summary>The same for a tool of a connection, judged by what the server declares, its name and any SQL in it.</summary>
    public static string? Of(McpTool tool, string arguments)
    {
        if (tool.ReadOnly) return null;
        var name = " " + Humps().Replace(tool.Name, " ").Replace('_', ' ').Replace('-', ' ').ToLowerInvariant() + " ";
        if (Removes().IsMatch(name) || Sql().IsMatch(arguments)) return I18n.T("silme");
        if (Pays().IsMatch(name)) return I18n.T("ödeme");
        if (Tells().IsMatch(name)) return I18n.T("gönderme ya da yayınlama");
        return tool.Destructive ? I18n.T("geri alınamayan bir değişiklik") : null;
    }

    /// <summary>Deleting a named folder of the project, such as a build output, is ordinary work.</summary>
    static bool Wide(string rest, string root)
    {
        if (!Recursive().IsMatch(rest)) return false;
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        foreach (Match m in Words().Matches(rest))
        {
            var w = m.Value.Trim('"', '\'').Replace('\\', '/');
            if (w == "" || Option().IsMatch(w)) continue;
            if (All().IsMatch(w)) return true;
            if (w.Contains('$') || w.Contains('%') || w.StartsWith("/tmp/", StringComparison.OrdinalIgnoreCase)) continue;
            string full;
            try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(BashDrive().Replace(w, "$1:/").Split('*', '?')[0], root)); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (full.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) continue;
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    // The place where a command begins, so that the same word inside a text does not count.
    const string Start = @"(?:^|[;&|(\n{]\s*|\bsudo\s+|\bcmd(?:\.exe)?\s+/c\s+[""']?|-Command\s+[""']?)";
    [GeneratedRegex(Start + @"(?:format(?:\.com)?\s+[a-z]:|diskpart|format-volume|clear-disk|initialize-disk|remove-partition|bcdedit|cipher\s+/w|vssadmin\s+delete|mkfs|dd\s[^;\n]*\bof=/dev/|shutdown|restart-computer|stop-computer|reg(?:\.exe)?\s+delete|remove-item\s[^;|\n]*\bHK(?:LM|CU):|net\s+user\s+\S+\s+\S|sc(?:\.exe)?\s+delete|set-mppreference|netsh\s+advfirewall)", I)] private static partial Regex System();
    [GeneratedRegex(Start + @"git(?:\s+-[cC]\s+(?:""[^""]*""|\S+)|\s+--?\S+)*\s+(?:push\b[^;&|\n]*\s(?:-f\b|--force|--mirror|--delete|\+\S)|reset\b[^;&|\n]*\s--hard|clean\b[^;&|\n]*\s-\w*f|(?:checkout|restore)\s+(?:--\s+)?\.(?=\s|$)|stash\s+(?:drop|clear)|filter-(?:branch|repo)|reflog\s+expire|remote\s+(?:set-url|add)\s)", I)] private static partial Regex Git();
    [GeneratedRegex(Start + @"(?:gh\s+(?:repo|release|secret)\s+delete|(?:terraform|pulumi|cdk|terragrunt)\s+destroy|kubectl\s+delete|(?:az|aws|gcloud)\s[^;|\n]*\b(?:delete|terminate)|docker\s+(?:system\s+prune|volume\s+(?:prune|rm))|dropdb|(?:npx\s+)?(?:supabase\s+db\s+reset|prisma\s+migrate\s+reset))", I)] private static partial Regex Service();
    [GeneratedRegex(@"\b(?:psql|mysql|mariadb|sqlcmd|invoke-sqlcmd|sqlite3?|mongosh?|supabase)\b", I)] private static partial Regex Client();
    [GeneratedRegex(@"\b(?:drop\s+(?:table|database|schema)|truncate\s+(?:table\s)?|dropDatabase\b|delete\s+from\s+[\w.""\\\[\]]+\s*(?:;|$|[""'}]))", I)] private static partial Regex Sql();
    [GeneratedRegex(Start + @"(?:(?:npm|pnpm|yarn|cargo)\s+publish|dotnet\s+nuget\s+push|twine\s+upload|gem\s+push|gh\s+release\s+create|(?:npx\s+)?(?:vercel|netlify)\s[^;|\n]*--prod|terraform\s+apply|(?:npx\s+)?(?:firebase\s+deploy|wrangler\s+(?:deploy|publish)))", I)] private static partial Regex Release();
    [GeneratedRegex(@"\b(?:curl|wget|iwr|irm|invoke-webrequest|invoke-restmethod)\b[^;&\n]*\|\s*(?:sudo\s+)?(?:bash|sh|zsh|iex|invoke-expression|python\d?|node)\b|\b(?:iex|invoke-expression)\b[^;\n]*\b(?:iwr|irm|invoke-webrequest|invoke-restmethod|downloadstring)\b", I)] private static partial Regex Fetched();
    [GeneratedRegex(Start + @"(?:rm|rmdir|rd|del|erase|ri|remove-item)\b(?<what>[^;&|\n)}]*)", I)] private static partial Regex Delete();
    [GeneratedRegex(@"(?:^|\s)(?:-\w*r\w*\b|--recursive\b|/s\b)", I)] private static partial Regex Recursive();
    [GeneratedRegex(@"^(?:--?\w.*|/[a-z]|silentlycontinue|ignore|stop|\d?>.*)$", I)] private static partial Regex Option();
    [GeneratedRegex(@"^(?:\.{0,2}/*\*?(?:\.\*)?|(?:\./)?\.git/*|(?:~|\$HOME|\$\{HOME\}|\$env:USERPROFILE|%USERPROFILE%)/*\*?)$", I)] private static partial Regex All();
    [GeneratedRegex(@"^/([a-zA-Z])/")] private static partial Regex BashDrive();
    [GeneratedRegex("\"[^\"]*\"|'[^']*'|\\S+")] private static partial Regex Words();
    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")] private static partial Regex Humps();
    [GeneratedRegex(@" (?:delete|remove|destroy|drop|purge|erase|wipe|trash|truncate|terminate|revoke) ")] private static partial Regex Removes();
    [GeneratedRegex(@" (?:pay|payment|charge|refund|buy|purchase|checkout|transfer|withdraw|subscribe) ")] private static partial Regex Pays();
    [GeneratedRegex(@" (?:send|publish|reply|post|tweet|invite|share|deploy|release) ")] private static partial Regex Tells();
}
