using System;
using TaleWorlds.Library;

namespace MeritMod
{
    public sealed class MeritMapKingdomLabelItemVM : ViewModel
    {
        private bool _isVisible;
        private float _positionX;
        private float _positionY;
        private float _positionW;
        private string _labelText;
        private Color _labelColor;

        [DataSourceProperty] public bool IsVisible { get { return _isVisible; } set { if (_isVisible != value) { _isVisible = value; OnPropertyChangedWithValue(value, "IsVisible"); } } }
        [DataSourceProperty] public float PositionX { get { return _positionX; } set { if (_positionX != value) { _positionX = value; OnPropertyChangedWithValue(value, "PositionX"); } } }
        [DataSourceProperty] public float PositionY { get { return _positionY; } set { if (_positionY != value) { _positionY = value; OnPropertyChangedWithValue(value, "PositionY"); } } }
        [DataSourceProperty] public float PositionW { get { return _positionW; } set { if (_positionW != value) { _positionW = value; OnPropertyChangedWithValue(value, "PositionW"); } } }
        [DataSourceProperty] public string LabelText { get { return _labelText; } set { if (_labelText != value) { _labelText = value; OnPropertyChangedWithValue(value, "LabelText"); } } }
        [DataSourceProperty] public Color LabelColor { get { return _labelColor; } set { if (_labelColor != value) { _labelColor = value; OnPropertyChangedWithValue(value, "LabelColor"); } } }
        private float _alpha;
        [DataSourceProperty] public float Alpha { get { return _alpha; } set { if (Math.Abs(_alpha - value) > 0.001f) { _alpha = value; OnPropertyChangedWithValue(value, "Alpha"); } } }
    }

    public sealed class MeritMapKingdomLabelVM : ViewModel
    {
        private readonly MBBindingList<MeritMapKingdomLabelItemVM> _labels = new MBBindingList<MeritMapKingdomLabelItemVM>();
        [DataSourceProperty]
        public MBBindingList<MeritMapKingdomLabelItemVM> Labels { get { return _labels; } }
    }
}
