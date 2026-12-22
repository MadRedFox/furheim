namespace ValheimFurryProject;

public enum TurningMode { Disabled, Visual, Balanced, Realistic }

// Отдельный интерфейс сохраняет совместимость с дополнениями без меню.
public interface ITurningOptionsV1
{
    TurningMode Mode { get; }
    void CycleMode(int direction);
}
