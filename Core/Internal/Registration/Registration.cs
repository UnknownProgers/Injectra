using Injectra.Internal.Resolution;

namespace Injectra.Internal.Registration;

internal sealed record Registration(Binding Binding, Type[] Contracts, bool OwnsInstance, bool NonLazy);
