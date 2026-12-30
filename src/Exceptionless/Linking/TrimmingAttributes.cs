// The trimmer and the Native AOT compiler match these attributes by full name, so declaring them here
// annotates the library without targeting a newer framework.
namespace System.Diagnostics.CodeAnalysis {
    /// <summary>
    /// Tells the trimmer which members of a type are used through reflection.
    /// </summary>
    [AttributeUsage(AttributeTargets.GenericParameter | AttributeTargets.Parameter, Inherited = false)]
    internal sealed class DynamicallyAccessedMembersAttribute : Attribute {
        public DynamicallyAccessedMembersAttribute(DynamicallyAccessedMemberTypes memberTypes) {
            MemberTypes = memberTypes;
        }

        public DynamicallyAccessedMemberTypes MemberTypes { get; }
    }

    /// <summary>
    /// The subset of the framework's values that this library uses. The numbers must match the framework.
    /// </summary>
    [Flags]
    internal enum DynamicallyAccessedMemberTypes {
        PublicConstructors = 0x0003
    }
}
