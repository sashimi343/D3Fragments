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
        "Microsoft.EntityFrameworkCore.SqlServer" when SqlServerSelectFrom().IsMatch(selectSql) =>
            SqlServerSelectFrom().Replace(selectSql, "SELECT ${alias}.*${from} WITH (UPDLOCK, ROWLOCK)"),
        // 行ロックがなく、書き込みトランザクションはデータベース全体で直列になる
        "Microsoft.EntityFrameworkCore.Sqlite" => selectSql,
        _ => throw new NotSupportedException(string.Format(
            CultureInfo.CurrentCulture,
            ExceptionMessages.NotSupportedException_RowLockNotSupported,
            providerName,
            selectSql)),
    };

    // SQL Serverのヒントは、FROM句のテーブルの別名の直後に付ける。
    // 読む列がインデックスだけで足りると、インデックスのキーしかロックせず、他の列の更新を防げないため、行の本体を読むようにすべての列を取得する
    [GeneratedRegex(@"\ASELECT .+?(?<from>\r?\nFROM \[.+\] AS (?<alias>\[[^\]]+\]))", RegexOptions.CultureInvariant)]
    private static partial Regex SqlServerSelectFrom();
}
