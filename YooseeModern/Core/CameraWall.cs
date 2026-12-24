namespace YooseeModern.Core;

/// <summary>
/// Regras da grade: qual câmera está em cada quadro, qual está selecionada e o que está ampliado.
/// Câmeras em quadros fora da grade atual ficam lembradas e voltam quando a grade aumenta.
/// </summary>
public sealed class CameraWall
{
    public const int MaxTiles = 8;
    public static IReadOnlyList<int> Layouts { get; } = [1, 2, 4, 6, 8];

    private readonly string?[] _slots = new string?[MaxTiles];

    public CameraWall(int layout = 4, IEnumerable<string?>? slots = null, int selected = -1)
    {
        Layout = Layouts.Contains(layout) ? layout : 4;
        var index = 0;
        foreach (var id in (slots ?? []).Take(MaxTiles))
        {
            if (!string.IsNullOrEmpty(id) && !_slots.Contains(id))
                _slots[index] = id;
            index++;
        }
        Selected = selected >= 0 && selected < Layout && _slots[selected] is not null ? selected : FirstOpen();
    }

    public int Layout { get; private set; }
    /// <summary>Quadro selecionado, ou -1 se nenhuma câmera visível estiver aberta.</summary>
    public int Selected { get; private set; }
    public bool Expanded { get; private set; }
    public IReadOnlyList<string?> Slots => _slots;
    public string? SelectedId => Selected < 0 ? null : _slots[Selected];

    public static (int Columns, int Rows) Shape(int layout) => layout switch
    {
        1 => (1, 1),
        2 => (2, 1),
        4 => (2, 2),
        6 => (3, 2),
        _ => (4, 2)
    };

    public int IndexOf(string id) => Array.IndexOf(_slots, id);

    /// <summary>Abre no próximo quadro livre, aumentando a grade se preciso. Com tudo cheio, usa o selecionado.</summary>
    public int Open(string id)
    {
        var slot = IndexOf(id);
        if (slot < 0)
        {
            slot = Array.IndexOf(_slots, null);
            if (slot < 0)
                slot = Math.Max(Selected, 0);
            _slots[slot] = id;
        }
        if (slot >= Layout)
            Layout = Layouts.First(size => size > slot);
        Select(slot);
        return slot;
    }

    /// <summary>Coloca a câmera em um quadro. Se ela já estava aberta, as duas trocam de lugar.</summary>
    public void Place(string id, int slot)
    {
        if (slot < 0 || slot >= Layout)
            return;
        var previous = IndexOf(id);
        if (previous >= 0)
            _slots[previous] = _slots[slot];
        _slots[slot] = id;
        Select(slot);
    }

    public void Close(int slot)
    {
        if (slot < 0 || slot >= MaxTiles || _slots[slot] is null)
            return;
        _slots[slot] = null;
        if (slot != Selected)
            return;
        Expanded = false;
        Selected = FirstOpen();
    }

    public void CloseAll()
    {
        Array.Clear(_slots);
        Selected = -1;
        Expanded = false;
    }

    public void Select(int slot)
    {
        if (slot < 0 || slot >= Layout || _slots[slot] is null)
            return;
        // Ampliada, a tela passa a mostrar a nova câmera selecionada.
        Selected = slot;
    }

    public void SetLayout(int layout)
    {
        if (!Layouts.Contains(layout))
            return;
        Expanded = false;
        if (layout < Layout)
        {
            // Aproveita os quadros vazios e mantém a selecionada à vista.
            var selected = SelectedId;
            var open = _slots.Where(id => id is not null).ToList();
            if (selected is not null && open.IndexOf(selected) >= layout)
            {
                open.Remove(selected);
                open.Insert(layout - 1, selected);
            }
            Array.Clear(_slots);
            for (var i = 0; i < open.Count; i++)
                _slots[i] = open[i];
            Selected = selected is null ? -1 : IndexOf(selected);
        }
        Layout = layout;
        if (Selected < 0)
            Selected = FirstOpen();
    }

    public void SetExpanded(bool expanded) => Expanded = expanded && Selected >= 0;

    /// <summary>Remove câmeras que não pertencem mais à conta.</summary>
    public void Keep(IReadOnlySet<string> ids)
    {
        for (var slot = 0; slot < MaxTiles; slot++)
            if (_slots[slot] is { } id && !ids.Contains(id))
                Close(slot);
    }

    private int FirstOpen() => Array.FindIndex(_slots, 0, Layout, id => id is not null);
}
