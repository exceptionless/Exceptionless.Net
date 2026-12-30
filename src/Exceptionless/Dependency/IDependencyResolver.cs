using System;
using System.Diagnostics.CodeAnalysis;

namespace Exceptionless.Dependency {
    public interface IDependencyResolver : IDisposable {
        object Resolve(Type serviceType);
        void Register(Type serviceType, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type concreteType);
        void Register(Type serviceType, Func<object> activator);
    }
}
