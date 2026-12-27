using System.Globalization;
using System.Text.RegularExpressions;

namespace D3Fragments.EFCore;

// 集約ルートの行をIDで検索するSELECT文に、DBMSごとの行ロックを付ける
internal static partial class RowLockSql
{
    public static string Add(string? providerName, string selectSql) => providerName switch
    {
        "Npgsql.EntityFrameworkCore.PostgreSQL" => selectSql + Environment.NewLine + "FOR UPDATE",
        // 一致しない場合にそのまま返すと、ロックしないまま処理が続いてしまうため、例外にする
        "Microsoft.EntityFrameworkCore.SqlServer" when SqlServerFromClause().IsMatch(selectSql) =>
            SqlServerFromClause().Replace(selectSql, "$0 WITH (UPDLOCK, ROWLOCK)", 1),
        // 行ロックがなく、書き込みトランザクションはデータベース全体で直列になる
        "Microsoft.EntityFrameworkCore.Sqlite" => selectSql,
        _ => throw new NotSupportedException(string.Format(
            CultureInfo.CurrentCulture,
            ExceptionMessages.NotSupportedException_RowLockNotSupported,
            providerName,
            selectSql)),
    };

    // SQL Serverのヒントは、FROM句のテーブルの別名の直後に付ける
    [GeneratedRegex(@"^FROM \[.+\] AS \[[^\]]+\]", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SqlServerFromClause();
}
