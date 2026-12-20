using System.Globalization;
using System.Text.Json;
using AgentNotes.Modeling;
using Microsoft.FSharp.Core;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

internal static class ConceptFilterParser
{
    public static ConceptFilter? ParseOptional(JsonElement? whereElement)
    {
        if (!whereElement.HasValue)
            return null;

        var el = whereElement.Value;
        if (el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        if (el.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("where must be a JSON object.");

        return ParseObject(el);
    }

    public static ConceptFilter? FromStringMap(IReadOnlyDictionary<string, string>? where)
    {
        if (where is null || where.Count == 0)
            return null;

        var clauses = new List<ConceptFilter>(where.Count);
        foreach (var kv in where)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
                continue;
            clauses.Add(ConceptFilterModule.eq(kv.Key.Trim(), kv.Value.Trim()));
        }

        return CombineAnd(clauses);
    }

    private static ConceptFilter? ParseObject(JsonElement obj)
    {
        var clauses = new List<ConceptFilter>();

        string? connectedToRaw = null;
        string? outgoingToRaw = null;
        string? incomingFromRaw = null;
        string? edgeKindRaw = null;
        string? hasOutgoingRaw = null;
        string? hasIncomingRaw = null;
        var hasConnectedTo = false;
        var hasOutgoingTo = false;
        var hasIncomingFrom = false;
        var hasEdgeKind = false;
        var hasOutgoing = false;
        var hasIncoming = false;

        foreach (var prop in obj.EnumerateObject())
        {
            var key = prop.Name.Trim();
            if (key.Equals("connected_to", StringComparison.OrdinalIgnoreCase)
                || key.Equals("connectedTo", StringComparison.OrdinalIgnoreCase))
            {
                hasConnectedTo = true;
                connectedToRaw = ReadScalarOrNull(prop.Value, key);
            }
            else if (key.Equals("outgoing_to", StringComparison.OrdinalIgnoreCase)
                     || key.Equals("outgoingTo", StringComparison.OrdinalIgnoreCase))
            {
                hasOutgoingTo = true;
                outgoingToRaw = ReadScalarOrNull(prop.Value, key);
            }
            else if (key.Equals("incoming_from", StringComparison.OrdinalIgnoreCase)
                     || key.Equals("incomingFrom", StringComparison.OrdinalIgnoreCase))
            {
                hasIncomingFrom = true;
                incomingFromRaw = ReadScalarOrNull(prop.Value, key);
            }
            else if (key.Equals("edge_kind", StringComparison.OrdinalIgnoreCase)
                     || key.Equals("edgeKind", StringComparison.OrdinalIgnoreCase))
            {
                hasEdgeKind = true;
                edgeKindRaw = ReadScalarOrNull(prop.Value, key);
            }
            else if (key.Equals("has_outgoing", StringComparison.OrdinalIgnoreCase)
                     || key.Equals("hasOutgoing", StringComparison.OrdinalIgnoreCase))
            {
                hasOutgoing = true;
                hasOutgoingRaw = ReadScalarOrNull(prop.Value, key);
            }
            else if (key.Equals("has_incoming", StringComparison.OrdinalIgnoreCase)
                     || key.Equals("hasIncoming", StringComparison.OrdinalIgnoreCase))
            {
                hasIncoming = true;
                hasIncomingRaw = ReadScalarOrNull(prop.Value, key);
            }
        }

        if (hasConnectedTo || hasOutgoingTo || hasIncomingFrom || hasEdgeKind)
        {
            var ekOpt = FSharpOption<BundleEdgeKind>.None;
            if (!string.IsNullOrWhiteSpace(edgeKindRaw))
            {
                var parsedEdge = BundleEdgeKindModule.parse(edgeKindRaw);
                if (parsedEdge is null)
                    throw new ArgumentException($"Unsupported edge_kind '{edgeKindRaw}'.");
                ekOpt = FSharpOption<BundleEdgeKind>.Some(parsedEdge.Value);
            }

            if (!string.IsNullOrWhiteSpace(connectedToRaw))
                clauses.Add(ConceptFilter.NewConnectedTo(ParseNodeId(connectedToRaw), ekOpt));

            if (!string.IsNullOrWhiteSpace(outgoingToRaw))
                clauses.Add(ConceptFilter.NewOutgoingTo(ParseNodeId(outgoingToRaw), ekOpt));

            if (!string.IsNullOrWhiteSpace(incomingFromRaw))
                clauses.Add(ConceptFilter.NewIncomingFrom(ParseNodeId(incomingFromRaw), ekOpt));

            if (string.IsNullOrWhiteSpace(connectedToRaw)
                && string.IsNullOrWhiteSpace(outgoingToRaw)
                && string.IsNullOrWhiteSpace(incomingFromRaw)
                && FSharpOption<BundleEdgeKind>.get_IsSome(ekOpt))
            {
                clauses.Add(ConceptFilter.NewEdgeKind(ekOpt.Value));
            }
        }

        if (hasOutgoing && !string.IsNullOrWhiteSpace(hasOutgoingRaw))
        {
            var parsedOut = BundleEdgeKindModule.parse(hasOutgoingRaw)
                ?? throw new ArgumentException($"Unsupported has_outgoing edge_kind '{hasOutgoingRaw}'.");
            clauses.Add(ConceptFilter.NewHasOutgoing(parsedOut.Value));
        }

        if (hasIncoming && !string.IsNullOrWhiteSpace(hasIncomingRaw))
        {
            var parsedIn = BundleEdgeKindModule.parse(hasIncomingRaw)
                ?? throw new ArgumentException($"Unsupported has_incoming edge_kind '{hasIncomingRaw}'.");
            clauses.Add(ConceptFilter.NewHasIncoming(parsedIn.Value));
        }

        foreach (var prop in obj.EnumerateObject())
        {
            var key = prop.Name.Trim();
            if (string.IsNullOrEmpty(key))
                continue;

            if (key.Equals("connected_to", StringComparison.OrdinalIgnoreCase)
                || key.Equals("connectedTo", StringComparison.OrdinalIgnoreCase)
                || key.Equals("outgoing_to", StringComparison.OrdinalIgnoreCase)
                || key.Equals("outgoingTo", StringComparison.OrdinalIgnoreCase)
                || key.Equals("incoming_from", StringComparison.OrdinalIgnoreCase)
                || key.Equals("incomingFrom", StringComparison.OrdinalIgnoreCase)
                || key.Equals("edge_kind", StringComparison.OrdinalIgnoreCase)
                || key.Equals("edgeKind", StringComparison.OrdinalIgnoreCase)
                || key.Equals("has_outgoing", StringComparison.OrdinalIgnoreCase)
                || key.Equals("hasOutgoing", StringComparison.OrdinalIgnoreCase)
                || key.Equals("has_incoming", StringComparison.OrdinalIgnoreCase)
                || key.Equals("hasIncoming", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (key.Equals("and", StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind != JsonValueKind.Array)
                    throw new ArgumentException("where.and must be a JSON array of filter objects.");
                var items = new List<ConceptFilter>();
                foreach (var item in prop.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        throw new ArgumentException("Each element of where.and must be a JSON object.");
                    var parsed = ParseObject(item);
                    if (parsed is not null)
                        items.Add(parsed);
                }
                if (items.Count > 0)
                    clauses.Add(ConceptFilterModule.andAll(items));
                continue;
            }

            if (key.Equals("or", StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind != JsonValueKind.Array)
                    throw new ArgumentException("where.or must be a JSON array of filter objects.");
                var items = new List<ConceptFilter>();
                foreach (var item in prop.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        throw new ArgumentException("Each element of where.or must be a JSON object.");
                    var parsed = ParseObject(item);
                    if (parsed is not null)
                        items.Add(parsed);
                }
                clauses.Add(items.Count == 0
                    ? ConceptFilter.MatchNone
                    : ConceptFilterModule.orAny(items));
                continue;
            }

            if (key.Equals("not", StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("where.not must be a JSON filter object.");
                var inner = ParseObject(prop.Value) ?? ConceptFilter.MatchAll;
                clauses.Add(ConceptFilterModule.notFilter(inner));
                continue;
            }

            if (key.Equals("subdir", StringComparison.OrdinalIgnoreCase))
            {
                var sub = ReadScalarOrNull(prop.Value, key);
                if (!string.IsNullOrWhiteSpace(sub))
                    clauses.Add(ConceptFilter.NewSubdir(sub));
                continue;
            }

            if (key.Equals("tag", StringComparison.OrdinalIgnoreCase))
            {
                clauses.AddRange(ParseFieldExpression("tag", prop.Value));
                continue;
            }

            clauses.AddRange(ParseFieldExpression(key, prop.Value));
        }

        return CombineAnd(clauses);
    }

    private static IEnumerable<ConceptFilter> ParseFieldExpression(string key, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                yield return ConceptFilterModule.notFilter(ConceptFilterModule.exists(key));
                yield break;

            case JsonValueKind.String:
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
            {
                var scalar = ReadScalarOrNull(value, key);
                if (!string.IsNullOrWhiteSpace(scalar))
                {
                    yield return key.Equals("tag", StringComparison.OrdinalIgnoreCase)
                        ? ConceptFilter.NewTag(scalar)
                        : ConceptFilterModule.eq(key, scalar);
                }
                yield break;
            }

            case JsonValueKind.Array:
            {
                var list = ReadStringArray(value, key);
                yield return list.Count == 0
                    ? ConceptFilter.MatchNone
                    : ConceptFilterModule.inValues(key, list);
                yield break;
            }

            case JsonValueKind.Object:
            {
                var opClauses = new List<ConceptFilter>();
                foreach (var opProp in value.EnumerateObject())
                {
                    var op = opProp.Name.Trim().ToLowerInvariant();
                    switch (op)
                    {
                        case "eq":
                        {
                            var v = ReadScalarOrNull(opProp.Value, $"{key}.eq");
                            if (v is null)
                                opClauses.Add(ConceptFilterModule.notFilter(ConceptFilterModule.exists(key)));
                            else if (key.Equals("tag", StringComparison.OrdinalIgnoreCase))
                                opClauses.Add(ConceptFilter.NewTag(v));
                            else
                                opClauses.Add(ConceptFilterModule.eq(key, v));
                            break;
                        }
                        case "neq":
                        case "ne":
                        {
                            var v = ReadScalarOrNull(opProp.Value, $"{key}.{op}");
                            if (v is null)
                                opClauses.Add(ConceptFilterModule.exists(key));
                            else
                                opClauses.Add(ConceptFilterModule.neq(key, v));
                            break;
                        }
                        case "in":
                        {
                            var list = ReadStringArray(opProp.Value, $"{key}.in");
                            opClauses.Add(list.Count == 0
                                ? ConceptFilter.MatchNone
                                : ConceptFilterModule.inValues(key, list));
                            break;
                        }
                        case "not_in":
                        case "notin":
                        case "nin":
                        {
                            var list = ReadStringArray(opProp.Value, $"{key}.{op}");
                            if (list.Count > 0)
                                opClauses.Add(ConceptFilterModule.notFilter(ConceptFilterModule.inValues(key, list)));
                            break;
                        }
                        case "contains":
                        {
                            var v = ReadScalarOrNull(opProp.Value, $"{key}.contains");
                            if (!string.IsNullOrWhiteSpace(v))
                                opClauses.Add(ConceptFilterModule.contains(key, v));
                            break;
                        }
                        case "exists":
                        {
                            if (opProp.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                                throw new ArgumentException($"{key}.exists must be a boolean.");
                            var wantExists = opProp.Value.GetBoolean();
                            opClauses.Add(wantExists
                                ? ConceptFilterModule.exists(key)
                                : ConceptFilterModule.notFilter(ConceptFilterModule.exists(key)));
                            break;
                        }
                        default:
                            throw new ArgumentException($"Unsupported filter operator '{opProp.Name}' on field '{key}'. Supported: eq, neq, in, not_in, contains, exists.");
                    }
                }

                foreach (var c in opClauses)
                    yield return c;
                yield break;
            }

            default:
                throw new ArgumentException($"Unsupported filter value kind '{value.ValueKind}' for field '{key}'.");
        }
    }

    private static string? ReadScalarOrNull(JsonElement el, string fieldLabel) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => el.GetString()?.Trim(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => el.TryGetInt64(out var l)
            ? l.ToString(CultureInfo.InvariantCulture)
            : el.GetDouble().ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"Filter field '{fieldLabel}' expected a scalar value, got {el.ValueKind}.")
    };

    private static List<string> ReadStringArray(JsonElement el, string fieldLabel)
    {
        if (el.ValueKind != JsonValueKind.Array)
            throw new ArgumentException($"Filter '{fieldLabel}' expected a JSON array.");

        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            var s = ReadScalarOrNull(item, fieldLabel);
            if (!string.IsNullOrWhiteSpace(s))
                list.Add(s);
        }
        return list;
    }

    private static BundleNodeId ParseNodeId(string rawTarget)
    {
        var trimmed = rawTarget.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absUri) && !absUri.IsFile)
            return BundleNodeId.NewExternal(absUri.OriginalString);
        return BundleNodeId.NewConcept(ConceptId.Parse(trimmed).Value);
    }

    private static ConceptFilter? CombineAnd(List<ConceptFilter> clauses) => clauses.Count switch
    {
        0 => null,
        1 => clauses[0],
        _ => ConceptFilterModule.andAll(clauses)
    };
}
