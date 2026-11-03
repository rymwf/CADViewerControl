using System.Collections.ObjectModel;

namespace Demo.Presenters
{
    public sealed class EntityLayerNode
    {
        public EntityLayerNode(string name)
        {
            Name = name;
            Children = new ObservableCollection<EntityItemNode>();
        }

        public string Name { get; }

        public ObservableCollection<EntityItemNode> Children { get; }

        public string DisplayName => $"{Name} ({Children.Count})";
    }

    public sealed class EntityItemNode
    {
        public EntityItemNode(int id, string displayName, bool hasGeometry)
        {
            Id = id;
            DisplayName = displayName;
            HasGeometry = hasGeometry;
        }

        public int Id { get; }

        public string DisplayName { get; }

        public bool HasGeometry { get; }
    }
}
