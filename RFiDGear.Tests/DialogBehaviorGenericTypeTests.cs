using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

using RFiDGear.UI.MVVMDialogs.Behaviors;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// <c>DialogBehavior</c> decides whether a resource of the application is a dialog presenter by asking whether its type
    /// implements or derives from a constructed form of the generic <c>IDialogBoxPresenter&lt;&gt;</c>. These tests pin the
    /// answer of that question for the shapes of types that occur: the method is private, so it is called by reflection.
    /// </summary>
    public class DialogBehaviorGenericTypeTests
    {
        private static readonly MethodInfo IsAssignable = typeof(DialogBehavior).GetMethod(
            "IsAssignableToGenericType",
            BindingFlags.NonPublic | BindingFlags.Static)!;

        [Theory]
        [InlineData(typeof(ImplementsDirectly), typeof(ISample<>), true)]
        [InlineData(typeof(InheritsTheInterface), typeof(ISample<>), true)]
        [InlineData(typeof(ImplementsAnInterfaceThatExtendsIt), typeof(ISample<>), true)]
        [InlineData(typeof(IExtendsSample), typeof(ISample<>), true)]
        [InlineData(typeof(ISample<string>), typeof(ISample<>), true)]
        [InlineData(typeof(ISample<>), typeof(ISample<>), true)]
        [InlineData(typeof(DerivesFromGenericClass), typeof(GenericBase<>), true)]
        [InlineData(typeof(DerivesFromThatAgain), typeof(GenericBase<>), true)]
        [InlineData(typeof(GenericBase<int>), typeof(GenericBase<>), true)]
        [InlineData(typeof(Unrelated), typeof(ISample<>), false)]
        [InlineData(typeof(ImplementsAnotherGenericInterface), typeof(ISample<>), false)]
        [InlineData(typeof(DerivesFromGenericClass), typeof(ISample<>), false)]
        [InlineData(typeof(ImplementsDirectly), typeof(GenericBase<>), false)]
        [InlineData(typeof(object), typeof(ISample<>), false)]
        [InlineData(typeof(string), typeof(ISample<>), false)]
        public void TheTypeIsAssignable_OnlyToAConstructedFormOfTheGenericDefinition(Type given, Type genericDefinition, bool expected)
        {
            var answer = (bool)IsAssignable.Invoke(null, new object[] { given, genericDefinition })!;

            Assert.Equal(expected, answer);
        }

        // The type parameters are the point of these types: the method under test asks whether a type is built from a generic
        // definition, so the definitions must be generic although nothing uses the parameter.
        [SuppressMessage("Major Code Smell", "S2326:Unused type parameters should be removed", Justification = "The generic definition is what the test looks for.")]
        private interface ISample<T>
        {
        }

        [SuppressMessage("Major Code Smell", "S2326:Unused type parameters should be removed", Justification = "A generic definition that is not the one that is asked for.")]
        private interface IOther<T>
        {
        }

        private interface IExtendsSample : ISample<int>
        {
        }

        [SuppressMessage("Major Code Smell", "S2326:Unused type parameters should be removed", Justification = "The generic base class is what the test looks for.")]
        private abstract class GenericBase<T>
        {
        }

        private sealed class ImplementsDirectly : ISample<string>
        {
        }

        private class Parent : ISample<decimal>
        {
        }

        private sealed class InheritsTheInterface : Parent
        {
        }

        private sealed class ImplementsAnInterfaceThatExtendsIt : IExtendsSample
        {
        }

        private class DerivesFromGenericClass : GenericBase<int>
        {
        }

        private sealed class DerivesFromThatAgain : DerivesFromGenericClass
        {
        }

        private sealed class ImplementsAnotherGenericInterface : IOther<string>
        {
        }

        private sealed class Unrelated
        {
        }
    }
}
