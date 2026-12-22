using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MVRSharp.Models
{
    /// <summary>A node with a <c>ChildList</c>: a layer, a group or a parametric object.</summary>
    public interface IMvrObjectContainer
    {
        MvrObjectCollection Children { get; }
    }

    /// <summary>
    /// The objects below a layer, group or parametric object. Keeps <see cref="MvrObject.Parent"/> up to date.
    /// An object can only be in one collection at a time; remove it from the old one first.
    /// </summary>
    public sealed class MvrObjectCollection : Collection<MvrObject>
    {
        private readonly MvrNode _owner;

        internal MvrObjectCollection(MvrNode owner)
        {
            _owner = owner;
        }

        /// <summary>All objects of the collection and everything below them, parents before their children.</summary>
        public IEnumerable<MvrObject> Descendants()
        {
            var pending = new Stack<MvrObject>();
            for (var i = Count - 1; i >= 0; i--) pending.Push(this[i]);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                yield return current;
                if (!(current is IMvrObjectContainer container)) continue;
                for (var i = container.Children.Count - 1; i >= 0; i--) pending.Push(container.Children[i]);
            }
        }

        protected override void InsertItem(int index, MvrObject item)
        {
            Attach(item);
            base.InsertItem(index, item);
        }

        protected override void SetItem(int index, MvrObject item)
        {
            var old = this[index];
            if (ReferenceEquals(old, item)) return;
            Attach(item);
            old.Parent = null;
            base.SetItem(index, item);
        }

        protected override void RemoveItem(int index)
        {
            this[index].Parent = null;
            base.RemoveItem(index);
        }

        protected override void ClearItems()
        {
            foreach (var item in this) item.Parent = null;
            base.ClearItems();
        }

        private void Attach(MvrObject item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (item.Parent != null)
                throw new InvalidOperationException("The object already has a parent; remove it there first.");
            for (MvrNode? node = _owner; node != null; node = (node as MvrObject)?.Parent)
            {
                if (ReferenceEquals(node, item)) throw new InvalidOperationException("An object cannot be its own descendant.");
            }

            item.Parent = _owner;
        }
    }
}
