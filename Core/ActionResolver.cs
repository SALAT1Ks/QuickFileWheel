using QuickFileWheel.Models;

namespace QuickFileWheel.Core;

/// <summary>
/// Resolves applicable converters for the current file selection and radial menu category.
/// </summary>
public sealed class ActionResolver
{
    private readonly IReadOnlyList<IFileConverter> _converters;
    private readonly IReadOnlyList<string>? _demoIds;

    public ActionResolver(IEnumerable<IFileConverter> converters, IEnumerable<string>? demoConverterIds = null)
    {
        _converters = converters?.ToList() ?? throw new ArgumentNullException(nameof(converters));
        _demoIds = demoConverterIds?.ToList();
    }

    public IReadOnlyList<IFileConverter> AllConverters => _converters;

    /// <summary>
    /// Returns converters matching <paramref name="category"/> for the given <paramref name="files"/>.
    /// When real files are passed, only converters with <see cref="IFileConverter.CanHandle"/> returning true are shown.
    /// In demo mode (or when no files are selected), returns the curated demo set.
    /// </summary>
    public IReadOnlyList<IFileConverter> Resolve(
        IReadOnlyList<FileItem> files,
        ActionCategory category,
        bool isDemoMode = false)
    {
        if (isDemoMode || files.Count == 0)
        {
            return ResolveDemo(category);
        }

        return _converters
            .Where(converter => converter.Category == category && converter.CanHandle(files))
            .ToList();
    }

    public IReadOnlyList<IFileConverter> ResolveDemo(ActionCategory category)
    {
        IEnumerable<IFileConverter> candidates = _converters.Where(c => c.Category == category);

        if (_demoIds is not null)
        {
            var byId = candidates.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
            var curated = new List<IFileConverter>();
            foreach (string id in _demoIds)
            {
                if (byId.TryGetValue(id, out IFileConverter? converter))
                {
                    curated.Add(converter);
                }
            }
            if (curated.Count > 0)
            {
                return curated;
            }
        }

        return candidates
            .DistinctBy(c => c.ShortLabel, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
    }
}
