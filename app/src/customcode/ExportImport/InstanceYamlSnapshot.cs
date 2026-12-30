namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

public static class InstanceYamlSnapshot
{
    public static T Create<T>(Jetveo.Runtime.Api.Data.IEntityTable<T> set, Guid id, Action<T> fill)
        where T : class, Jetveo.Runtime.Api.Data.IBusinessEntity, new()
    {
        var init = id == Guid.Empty ? set.New() : set.New(id);
        fill?.Invoke(init);
        return set.Add(init);
    }

    private static readonly Dictionary<Type, MethodInfo> StateSetters = new Dictionary<Type, MethodInfo>();

    public static void SetState(object entity, object state)
    {
        if (entity == null) throw new ArgumentNullException(nameof(entity));
        if (state == null) throw new ArgumentNullException(nameof(state));
        MethodInfo setter;
        lock (StateSetters)
        {
            if (!StateSetters.TryGetValue(entity.GetType(), out setter))
            {
                for (var t = entity.GetType(); t != null && setter == null; t = t.BaseType)
                    setter = t.GetMethod("SetCurrentStateInternal", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { state.GetType() }, null);
                StateSetters[entity.GetType()] = setter;
            }
        }
        if (setter == null)
            throw new InvalidOperationException($"This platform version has no SetCurrentStateInternal on {entity.GetType().Name} - the snapshot import cannot set a state without its workflow. Do not import business data until InstanceYamlSnapshot is adapted.");
        setter.Invoke(entity, new[] { state });
    }

    public static void Stamp(TimeStamp entity, DateTime? created, BusinessUser<UserProfile> createdBy, DateTime? modified, BusinessUser<UserProfile> modifiedBy)
    {
        if (entity == null) return;
        if (created.HasValue) entity.DateCreated = created.Value;
        if (createdBy != null) entity.CreatedBy = createdBy;
        if (modified.HasValue) entity.DateModified = modified.Value;
        if (modifiedBy != null) entity.ModifiedBy = modifiedBy;
    }
}
