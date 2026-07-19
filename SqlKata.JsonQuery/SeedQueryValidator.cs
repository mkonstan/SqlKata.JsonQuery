using System.Collections;
using global::SqlKata;
using SqlQuery = global::SqlKata.Query;

namespace SqlKata.JsonQuery;

internal static class SeedQueryValidator
{
    private static readonly HashSet<string> BasicOperators =
        ["=", "!=", "<>", "<", "<=", ">", ">="];

    internal static void Validate(SqlQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!string.Equals(query.Method, "select", StringComparison.Ordinal)
            || query.IsDistinct
            || !string.IsNullOrEmpty(query.QueryAlias)
            || !string.IsNullOrEmpty(query.EngineScope)
            || query.Includes.Count != 0
            || query.Variables.Count != 0
            || query.Parent is not null)
        {
            throw InvalidSeed();
        }

        var fromCount = 0;

        foreach (var clause in query.Clauses)
        {
            if (!string.IsNullOrEmpty(clause.Engine))
            {
                throw InvalidSeed();
            }

            switch (clause.Component)
            {
                case "from" when clause.GetType() == typeof(FromClause):
                    fromCount++;
                    if (!IsRelationIdentifier(((FromClause)clause).Table))
                    {
                        throw InvalidSeed();
                    }

                    break;

                case "where" when clause is AbstractCondition condition:
                    if (!IsAcceptedCondition(condition))
                    {
                        throw InvalidSeed();
                    }

                    break;

                default:
                    throw InvalidSeed();
            }
        }

        if (fromCount != 1)
        {
            throw InvalidSeed();
        }
    }

    private static bool IsAcceptedCondition(AbstractCondition condition)
    {
        if (condition.IsOr || condition.IsNot)
        {
            return false;
        }

        return condition switch
        {
            BasicStringCondition text when text.GetType() == typeof(BasicStringCondition) =>
                IsBareIdentifier(text.Column)
                && text.Operator is "like" or "contains"
                && text.Value is string
                && text.EscapeCharacter is null or "" or "\\",

            BasicCondition basic when basic.GetType() == typeof(BasicCondition) =>
                IsBareIdentifier(basic.Column)
                && BasicOperators.Contains(basic.Operator)
                && IsBoundValue(basic.Value),

            BooleanCondition boolean when boolean.GetType() == typeof(BooleanCondition) =>
                IsBareIdentifier(boolean.Column),

            NullCondition nullable when nullable.GetType() == typeof(NullCondition) =>
                IsBareIdentifier(nullable.Column),

            _ when IsGenericCondition(condition, typeof(InCondition<>)) =>
                IsBareIdentifier(ReadString(condition, "Column"))
                && HasOnlyBoundValues(condition, "Values"),

            _ when IsGenericCondition(condition, typeof(BetweenCondition<>)) =>
                IsBareIdentifier(ReadString(condition, "Column"))
                && IsBoundValue(ReadValue(condition, "Lower"))
                && IsBoundValue(ReadValue(condition, "Higher")),

            _ => false,
        };
    }

    private static bool IsGenericCondition(AbstractCondition condition, Type openType)
    {
        var type = condition.GetType();
        return type.IsGenericType && type.GetGenericTypeDefinition() == openType;
    }

    private static string ReadString(AbstractCondition condition, string property) =>
        ReadValue(condition, property) as string ?? string.Empty;

    private static bool HasOnlyBoundValues(AbstractCondition condition, string property) =>
        ReadValue(condition, property) is IEnumerable values
        && values.Cast<object?>().All(IsBoundValue);

    private static object? ReadValue(AbstractCondition condition, string property) =>
        condition.GetType().GetProperty(property)?.GetValue(condition);

    private static bool IsBoundValue(object? value) =>
        value is not null
        and not UnsafeLiteral
        and not Variable
        and not AbstractQuery;

    private static bool IsRelationIdentifier(string value)
    {
        var parts = value.Split('.');
        return parts.Length is 1 or 2 && parts.All(IsBareIdentifier);
    }

    private static bool IsBareIdentifier(string value)
    {
        if (value.Length == 0 || !IsLeading(value[0]))
        {
            return false;
        }

        for (var i = 1; i < value.Length; i++)
        {
            if (!IsLeading(value[i]) && !char.IsAsciiDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLeading(char value) =>
        value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';

    private static ArgumentException InvalidSeed() =>
        new(
            "Query must be a plain SELECT seed with one table or view and optional simple bound AND predicates.",
            "query");
}
