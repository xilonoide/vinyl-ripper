using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VinylRipper.Discogs;

namespace VinylRipper.Windows.ViewModels;

/// <summary>
/// Nodo del árbol de fuentes: un grupo (Colección, Listas…) o una hoja que apunta a una lista
/// concreta de Discogs (<see cref="List"/> no nulo). Sólo las hojas cargan discos. Los grupos «Sellos» y
/// «Listas» admiten añadir hojas por URL (<see cref="AddKind"/>), y esas hojas se pueden quitar (<see cref="IsRemovable"/>).
/// </summary>
public sealed partial class SourceNode : ObservableObject
{
    public SourceNode(string name, string glyph, DiscogsListDescriptor? list = null)
    {
        Name = name;
        Glyph = glyph;
        List = list;
        _count = list?.Count;
    }

    public string Name { get; }

    /// <summary>Icono de texto que precede al nombre (📚, 📁, ♥…).</summary>
    public string Glyph { get; }

    public DiscogsListDescriptor? List { get; }

    public ObservableCollection<SourceNode> Children { get; } = [];

    public bool IsLeaf => List is not null;

    /// <summary>En un grupo, qué se le puede añadir por URL (sellos o listas); null si nada.</summary>
    public DiscogsListKind? AddKind { get; init; }

    public bool CanAdd => AddKind is not null;

    /// <summary>Hoja añadida a mano por URL: se puede quitar del árbol.</summary>
    public bool IsRemovable { get; init; }

    public string AddToolTip => AddKind == DiscogsListKind.Label ? "Añadir un sello por su URL de Discogs" : "Añadir una lista por su URL de Discogs";

    /// <summary>Número de discos; se actualiza al cargar la hoja.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private int? _count;

    public string CountText => Count is { } c ? c.ToString() : string.Empty;

    /// <summary>En una lista, discos sueltos cuyo año falta (la API de listas no lo da): si hay, sale el botón 📅.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowYearsButton), nameof(YearsToolTip))]
    private int _missingYears;

    /// <summary>Se están buscando ahora los años de esta lista.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowYearsButton), nameof(YearsToolTip))]
    private bool _isFindingYears;

    public bool ShowYearsButton => MissingYears > 0 || IsFindingYears;

    public string YearsToolTip => IsFindingYears
        ? "Buscando los años de sus discos… (pulsa para parar)"
        : MissingYears == 1 ? "1 disco sin año: buscarlo en Discogs" : $"{MissingYears} discos sin año: buscarlos en Discogs";

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSelected;

    /// <summary>Recorre el árbol en profundidad devolviendo todos los nodos.</summary>
    public IEnumerable<SourceNode> Flatten()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var n in child.Flatten())
                yield return n;
    }
}
