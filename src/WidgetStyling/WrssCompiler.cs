using System.Text;

namespace WidgetRail.WidgetStyling;

public static class WrssThemeCompiler
{
    public static WrssCompileResult Compile(WrssPackageResult package, WrssCompileOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        var compiled = Compile(package.Documents, options);
        var diagnostics = package.Diagnostics.Concat(compiled.Diagnostics).ToArray();
        var hasErrors = diagnostics.Any(item => item.Severity == WrssDiagnosticSeverity.Error);
        return new WrssCompileResult(hasErrors ? null : compiled.Theme, diagnostics);
    }

    public static WrssCompileResult Compile(
        IEnumerable<WrssDocument> documents,
        WrssCompileOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(documents);
        return Compile([new WrssThemeLayer(0, documents.ToArray(), options?.MotionScope ?? WrssMotionScope.Standalone)], options);
    }

    public static WrssCompileResult Compile(
        IEnumerable<WrssThemeLayer> layers,
        WrssCompileOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(layers);
        options ??= new WrssCompileOptions();
        var sourceDocuments = layers
            .Select((layer, index) => new { Layer = layer, Index = index })
            .OrderBy(item => item.Layer.Priority)
            .ThenBy(item => item.Index)
            .SelectMany(item => item.Layer.Documents.Select(document =>
                new LayeredDocument(document, item.Layer.Priority, item.Layer.MotionScope)))
            .ToArray();
        var diagnostics = new List<WrssDiagnostic>();
        var variables = new Dictionary<string, VariableDefinition>(StringComparer.Ordinal);
        foreach (var (name, value) in options.BuiltinVariables.OrderBy(item => item.Key, StringComparer.Ordinal))
            variables[name] = new VariableDefinition(value, new WrssSourceLocation("<host>", 1, 1));

        foreach (var sourceDocument in sourceDocuments)
        {
            foreach (var rule in sourceDocument.Document.Statements.OfType<WrssRule>())
            {
                var root = rule.Selectors.Count != 0 && rule.Selectors.All(selector => selector.IsRoot);
                foreach (var declaration in rule.Declarations.Where(item => item.Property.StartsWith("--", StringComparison.Ordinal)))
                {
                    if (!root)
                    {
                        Add(declaration.Location, "variable_scope", "Variables may be declared only in :root rules.");
                        continue;
                    }
                    variables[declaration.Property] = new VariableDefinition(declaration.Value, declaration.Location);
                }
            }
        }

        var resolvedVariables = new Dictionary<string, string>(StringComparer.Ordinal);
        var resolving = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in variables.Keys.Order(StringComparer.Ordinal)) ResolveVariable(name);

        var compiledRules = new List<WrssTheme.CompiledRule>();
        var motions = new Dictionary<string, WrssMotionRecipe>(StringComparer.Ordinal);
        var definitions = new HashSet<(int Priority, string Name)>();
        var cascadeOrder = 0;
        foreach (var sourceDocument in sourceDocuments)
        {
            foreach (var motion in sourceDocument.Document.Statements.OfType<WrssMotionDefinition>())
            {
                var recipe = motion.Recipe;
                var reserved = recipe.Name.StartsWith("wrail.", StringComparison.Ordinal);
                if (reserved && sourceDocument.MotionScope == WrssMotionScope.Widget || !reserved && sourceDocument.MotionScope is WrssMotionScope.Theme or WrssMotionScope.Platform)
                    Add(motion.Location, "motion_scope", "Global motions use the wrail. namespace. Widget recipes use a package-local name.");
                else if (reserved && recipe.Name is not ("wrail.slide" or "wrail.vertical-slide" or "wrail.layout" or "wrail.selection" or "wrail.reveal" or "wrail.fade" or "wrail.paging" or "wrail.cover-slide"))
                    Add(motion.Location, "unknown_platform_motion", "Unknown platform motion name.");
                else if (reserved && recipe.Name is not ("wrail.layout" or "wrail.selection") && recipe.Frames[0].Outgoing == null)
                    Add(motion.Location, "motion_role", "A platform page or section recipe must include an exit track at every keyframe.");
                else if (!definitions.Add((sourceDocument.LayerPriority, recipe.Name)) || definitions.Count > 64)
                    Add(motion.Location, "motion_limit", "Motion definitions must be unique within a layer and the theme is limited to 64 definitions.");
                else motions[recipe.Name] = recipe;
            }
            foreach (var rule in sourceDocument.Document.Statements.OfType<WrssRule>())
            {
                if (rule.Selectors.All(selector => selector.IsRoot)) continue;
                var declarations = new List<WrssTheme.CompiledDeclaration>();
                foreach (var declaration in rule.Declarations)
                {
                    if (declaration.Property.StartsWith("--", StringComparison.Ordinal)) continue;
                    if (!WrssPropertyCatalog.IsAllowed(declaration.Property)) continue;
                    if (!TrySubstituteVariables(declaration.Value, variables, resolvedVariables, resolving, out var value, out var substitutionError))
                    {
                        Add(declaration.Location, "invalid_variable", substitutionError);
                        continue;
                    }
                    if (!WrssPropertyCatalog.TryCompute(declaration.Property, value, out var computed, out var clamped, out var valueError))
                    {
                        Add(declaration.Location, "invalid_value", $"{declaration.Property}: {valueError}");
                        continue;
                    }
                    if (clamped)
                        Add(declaration.Location, "value_clamped", $"{declaration.Property} was clamped to {computed!.Text}.", WrssDiagnosticSeverity.Warning);
                    declarations.Add(new WrssTheme.CompiledDeclaration(declaration.Property, computed!, declaration.Order));
                }
                compiledRules.Add(new WrssTheme.CompiledRule(
                    rule.Selectors.Where(item => !item.IsRoot).ToArray(),
                    declarations,
                    sourceDocument.LayerPriority,
                    cascadeOrder++));
            }
        }

        WrssComputedValue? focusHighlight = null;
        if (resolvedVariables.TryGetValue("--focus-highlight", out var highlight) && highlight != "auto" &&
            !WrssPropertyCatalog.TryCompute("focus-outline-highlight", highlight, out focusHighlight, out _, out var highlightError))
            Add(variables["--focus-highlight"].Location, "invalid_value", $"--focus-highlight: {highlightError}");

        var hasErrors = diagnostics.Any(item => item.Severity == WrssDiagnosticSeverity.Error);
        return new WrssCompileResult(hasErrors ? null : new WrssTheme(compiledRules, focusHighlight, motions.AsReadOnly()), diagnostics);

        string? ResolveVariable(string name)
        {
            if (resolvedVariables.TryGetValue(name, out var existing)) return existing;
            if (!variables.TryGetValue(name, out var definition)) return null;
            if (!resolving.Add(name))
            {
                Add(definition.Location, "variable_cycle", $"Variable cycle detected at '{name}'.");
                return null;
            }
            if (!TrySubstituteVariables(definition.Value, variables, resolvedVariables, resolving, out var resolved, out var error))
            {
                Add(definition.Location, "invalid_variable", $"{name}: {error}");
                resolving.Remove(name);
                return null;
            }
            resolving.Remove(name);
            resolvedVariables[name] = resolved;
            return resolved;
        }

        void Add(WrssSourceLocation location, string code, string message, WrssDiagnosticSeverity severity = WrssDiagnosticSeverity.Error) =>
            diagnostics.Add(new WrssDiagnostic(location.Source, location.Line, location.Column, severity, code, message));
    }

    private static bool TrySubstituteVariables(
        string source,
        IReadOnlyDictionary<string, VariableDefinition> variables,
        Dictionary<string, string> resolved,
        HashSet<string> resolving,
        out string result,
        out string error)
    {
        var output = new StringBuilder();
        for (var index = 0; index < source.Length;)
        {
            var varIndex = source.IndexOf("var(", index, StringComparison.Ordinal);
            if (varIndex < 0)
            {
                if (output.Length + source.Length - index > WrssLimits.MaximumExpandedValueCharacters)
                {
                    result = string.Empty;
                    error = $"Expanded value exceeds {WrssLimits.MaximumExpandedValueCharacters} characters.";
                    return false;
                }
                output.Append(source, index, source.Length - index);
                break;
            }
            if (output.Length + varIndex - index > WrssLimits.MaximumExpandedValueCharacters)
            {
                result = string.Empty;
                error = $"Expanded value exceeds {WrssLimits.MaximumExpandedValueCharacters} characters.";
                return false;
            }
            output.Append(source, index, varIndex - index);
            var close = FindMatchingParenthesis(source, varIndex + 3);
            if (close < 0)
            {
                result = string.Empty;
                error = "var() is missing a closing parenthesis.";
                return false;
            }
            var argument = source[(varIndex + 4)..close];
            SplitVariableArgument(argument, out var name, out var fallback);
            if (!name.StartsWith("--", StringComparison.Ordinal))
            {
                result = string.Empty;
                error = $"'{name}' is not a custom property name.";
                return false;
            }

            string? replacement = null;
            if (resolved.TryGetValue(name, out var ready))
            {
                replacement = ready;
            }
            else if (variables.TryGetValue(name, out var definition))
            {
                if (!resolving.Add(name))
                {
                    result = string.Empty;
                    error = $"Variable cycle detected at '{name}'.";
                    return false;
                }
                if (!TrySubstituteVariables(definition.Value, variables, resolved, resolving, out replacement, out error))
                {
                    resolving.Remove(name);
                    result = string.Empty;
                    return false;
                }
                resolving.Remove(name);
                resolved[name] = replacement;
            }
            else if (fallback is not null)
            {
                if (!TrySubstituteVariables(fallback, variables, resolved, resolving, out replacement, out error))
                {
                    result = string.Empty;
                    return false;
                }
            }
            if (replacement is null)
            {
                result = string.Empty;
                error = $"Variable '{name}' is not defined and has no fallback.";
                return false;
            }
            if (output.Length + replacement.Length > WrssLimits.MaximumExpandedValueCharacters)
            {
                result = string.Empty;
                error = $"Expanded value exceeds {WrssLimits.MaximumExpandedValueCharacters} characters.";
                return false;
            }
            output.Append(replacement);
            index = close + 1;
        }
        result = output.ToString().Trim();
        error = string.Empty;
        return true;
    }

    private static int FindMatchingParenthesis(string source, int openIndex)
    {
        var depth = 0;
        for (var index = openIndex; index < source.Length; index++)
        {
            if (source[index] == '(') depth++;
            else if (source[index] == ')' && --depth == 0) return index;
        }
        return -1;
    }

    private static void SplitVariableArgument(string value, out string name, out string? fallback)
    {
        var depth = 0;
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '(') depth++;
            else if (value[index] == ')') depth--;
            else if (value[index] == ',' && depth == 0)
            {
                name = value[..index].Trim();
                fallback = value[(index + 1)..].Trim();
                return;
            }
        }
        name = value.Trim();
        fallback = null;
    }

    private sealed record VariableDefinition(string Value, WrssSourceLocation Location);
    private sealed record LayeredDocument(WrssDocument Document, int LayerPriority, WrssMotionScope MotionScope);
}
