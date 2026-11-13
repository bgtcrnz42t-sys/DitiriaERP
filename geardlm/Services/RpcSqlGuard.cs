using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexus.Services
{
    public enum RpcOperationKind
    {
        None = 0,
        Query,
        Execute
    }

    public readonly record struct RpcValidationResult(bool IsAllowed, RpcOperationKind Kind, string NormalizedSql, string Reason);

    /// <summary>
    /// Validates SQL statements arriving at the local mobile <c>/api/rpc</c> endpoint.
    /// Blocks DDL, multi-statement stacking, SQL comments, Firebird system/security catalogs,
    /// credential columns, and mutations to security configuration tables while staying
    /// backwards-compatible with legitimate Nexus Mobile inventory, sales, and ledger queries.
    /// </summary>
    public static partial class RpcSqlGuard
    {
        private static readonly Regex DangerousKeywordRegex = new(
            @"\b(DROP|ALTER|TRUNCATE|CREATE|RECREATE|GRANT|REVOKE|EXECUTE|EXEC|DECLARE|EXTERNAL|MERGE)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex SystemRelationRegex = new(
            @"\b(RDB\$|MON\$|SEC\$|PLG\$)[A-Z0-9_$]*\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex SensitiveColumnRegex = new(
            @"\b(PASSWORDHASH|MOBILESECRET|GEMINIAPIKEY|GMAILAPPPASSWORD)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex ProtectedTableRegex = new(
            @"\b(USERS|APPSETTINGS|MOBILEDEVICES)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex SelectWildcardRegex = new(
            @"\bSELECT\b[^;]*?(\*|\bFIRST\s+\d+\s*\*|\bSKIP\s+\d+\s*\*)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static RpcValidationResult Validate(string? sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
                return new(false, RpcOperationKind.None, "", "Invalid request: SQL required");

            string stripped = StripStringLiterals(sql, out bool hasComments, out bool unterminatedString);
            if (unterminatedString)
                return new(false, RpcOperationKind.None, "", "Operation not allowed: malformed SQL literal");

            if (hasComments)
                return new(false, RpcOperationKind.None, "", "Operation not allowed: SQL comments are blocked");

            // Allow at most one optional trailing semicolon after trimming whitespace
            string strippedNoTrailingSemi = stripped.TrimEnd();
            if (strippedNoTrailingSemi.EndsWith(';'))
                strippedNoTrailingSemi = strippedNoTrailingSemi[..^1];

            if (strippedNoTrailingSemi.Contains(';'))
                return new(false, RpcOperationKind.None, "", "Operation not allowed: multi-statement SQL is blocked");

            string upper = strippedNoTrailingSemi.TrimStart().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(upper))
                return new(false, RpcOperationKind.None, "", "Invalid request: SQL required");

            RpcOperationKind kind;
            if (StartsWithKeyword(upper, "SELECT") || StartsWithKeyword(upper, "WITH"))
                kind = RpcOperationKind.Query;
            else if (StartsWithKeyword(upper, "INSERT") || StartsWithKeyword(upper, "UPDATE") || StartsWithKeyword(upper, "DELETE"))
                kind = RpcOperationKind.Execute;
            else
                return new(false, RpcOperationKind.None, "", "Operation not allowed");

            if (DangerousKeywordRegex.IsMatch(strippedNoTrailingSemi))
                return new(false, RpcOperationKind.None, "", "Operation not allowed");

            foreach (Match m in SystemRelationRegex.Matches(strippedNoTrailingSemi))
            {
                if (!m.Value.Equals("RDB$DATABASE", StringComparison.OrdinalIgnoreCase))
                    return new(false, RpcOperationKind.None, "", "Operation not allowed: system catalog access is blocked");
            }

            if (SensitiveColumnRegex.IsMatch(strippedNoTrailingSemi))
                return new(false, RpcOperationKind.None, "", "Operation not allowed: restricted column access");

            if (ProtectedTableRegex.IsMatch(strippedNoTrailingSemi))
            {
                if (kind == RpcOperationKind.Execute)
                    return new(false, RpcOperationKind.None, "", "Operation not allowed: protected system table write");

                if (SelectWildcardRegex.IsMatch(strippedNoTrailingSemi))
                    return new(false, RpcOperationKind.None, "", "Operation not allowed: wildcard reads on protected tables are blocked");
            }

            // Trim optional trailing semicolon on the real SQL passed to Firebird DSQL
            string normalizedSql = sql.TrimEnd();
            if (normalizedSql.EndsWith(';'))
                normalizedSql = normalizedSql[..^1].TrimEnd();

            return new(true, kind, normalizedSql, "");
        }

        private static bool StartsWithKeyword(string upperTrimmedSql, string keyword)
        {
            if (!upperTrimmedSql.StartsWith(keyword, StringComparison.Ordinal))
                return false;

            if (upperTrimmedSql.Length == keyword.Length)
                return true;

            char next = upperTrimmedSql[keyword.Length];
            return char.IsWhiteSpace(next) || next == '(';
        }

        private static string StripStringLiterals(string sql, out bool hasComments, out bool unterminatedString)
        {
            hasComments = false;
            unterminatedString = false;
            var sb = new StringBuilder(sql.Length);
            bool inString = false;

            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                if (inString)
                {
                    if (c == '\'')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '\'')
                        {
                            i++; // Escaped single quote ''
                        }
                        else
                        {
                            inString = false;
                            sb.Append('\'');
                        }
                    }
                    continue;
                }

                if (c == '\'')
                {
                    inString = true;
                    sb.Append('\'');
                }
                else if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                {
                    hasComments = true;
                    return sb.ToString();
                }
                else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    hasComments = true;
                    return sb.ToString();
                }
                else if (c == '*' && i + 1 < sql.Length && sql[i + 1] == '/')
                {
                    hasComments = true;
                    return sb.ToString();
                }
                else
                {
                    sb.Append(c);
                }
            }

            if (inString)
                unterminatedString = true;

            return sb.ToString();
        }
    }
}
