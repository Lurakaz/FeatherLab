// Fake CommandSystem.Core for the FeatherLab harness.
using System;
using System.Reflection;
[assembly: AssemblyVersion("0.0.0.0")]

namespace CommandSystem
{
    public interface ICommand
    {
        string Command { get; }
        string[] Aliases { get; }
        string Description { get; }
        bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response);
    }

    public interface ICommandSender
    {
        void Respond(string message, bool success);
        string LogName { get; }
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class CommandHandlerAttribute : Attribute
    {
        public Type Handler;
        public CommandHandlerAttribute(Type type) { Handler = type; }
    }
}
