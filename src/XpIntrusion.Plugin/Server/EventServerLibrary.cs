using System;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.ServiceModel;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// XProtect's Event Server client library, VideoOS.EventServer.Communication, used by reflection. It is not in
    /// Milestone's NuGet packages and must never be shipped with the plugin, so the plugin is built without it and
    /// uses the Event Server's own copy, which the Event Server process has loaded already. Every type, method and
    /// property the plugin needs is looked up here, once: a library XProtect has changed fails at once, saying what
    /// is missing, instead of in the middle of a call.
    /// </summary>
    internal sealed class EventServerLibrary
    {
        public const string AssemblyName = "VideoOS.EventServer.Communication";

        private EventServerLibrary(Assembly assembly)
        {
            Type Find(string name) => assembly.GetType(name, throwOnError: false) ?? throw Missing(name);

            Type bindingFactory = Find("VideoOS.EventServer.Communication.BindingFactory");
            ConfigurationClient = Find("VideoOS.EventServer.Communication.Configuration.ConfigurationCommandTokenClient");
            AlarmClient = Find("VideoOS.EventServer.Communication.AlarmClient.AlarmCommandClientToken");
            AlarmDefinition = Find("VideoOS.EventServer.Communication.Configuration.AlarmDefinition");

            CreateBinding = Method(bindingFactory, "CreateBasicHttpBindingToken", typeof(bool));
            GetAlarmDefinitions = Method(ConfigurationClient, "GetAlarmDefinitions", typeof(string));
            GetEventTypes = Method(ConfigurationClient, "GetEventTypes", typeof(string), typeof(string));
            GetAlarmDataSettings = Method(ConfigurationClient, "GetAlarmDataSettings", typeof(string));
            CreateAlarmDefinition = Method(ConfigurationClient, "CreateAlarmDefinition", typeof(string), AlarmDefinition);
            UpdateAlarmDefinition = Method(ConfigurationClient, "UpdateAlarmDefinition", typeof(string), AlarmDefinition);
            GetAlarmLines = Method(AlarmClient, "GetAlarmLines", typeof(string), typeof(int), typeof(int), typeof(VideoOS.Platform.Proxy.Alarm.AlarmFilter));
            GetAlarm = Method(AlarmClient, "Get", typeof(string), typeof(Guid));
            UpdateAlarm = Method(AlarmClient, "UpdateAlarm", typeof(string), typeof(Guid), typeof(string), typeof(int), typeof(int), typeof(DateTime), typeof(string));

            foreach (string property in DefinitionProperties) Property(AlarmDefinition, property);
            EnableRule = Property(AlarmDefinition, "EnableRule").PropertyType;
            AlarmAction = Property(AlarmDefinition, "AlarmActions").PropertyType.GetElementType() ?? throw Missing("AlarmDefinition.AlarmActions element type");

            Type eventType = GetEventTypes.ReturnType.GetElementType() ?? throw Missing("EventType");
            foreach (string property in new[] { "ID", "GroupID", "Message" }) Property(eventType, property);
            Type priorities = Property(GetAlarmDataSettings.ReturnType, "Priorities").PropertyType;
            Type priority = priorities.GetElementType() ?? throw Missing("AlarmPriority");
            foreach (string property in new[] { "Number", "Name", "Id" }) Property(priority, property);

            if (Enum.GetNames(EnableRule).All(n => n != "Always")) throw Missing("EnableRule.Always");
        }

        /// <summary>Every property of an alarm definition the plugin sets or reads.</summary>
        private static readonly string[] DefinitionProperties =
        {
            "Id", "Name", "Description", "Enabled", "EventType", "Sources", "EnableRule", "TimeProfileId", "ManagementTimeoutTime",
            "Owner", "Priority", "Category", "MapType", "AutoClose", "AssignableToAdmins", "RelatedCameras", "TriggerEvents",
            "EnablingEvents", "DisablingEvents", "ManagementTimeoutEvents", "AlarmActions",
        };

        public Type ConfigurationClient { get; }

        public Type AlarmClient { get; }

        public Type AlarmDefinition { get; }

        public Type EnableRule { get; }

        public Type AlarmAction { get; }

        public MethodInfo CreateBinding { get; }

        public MethodInfo GetAlarmDefinitions { get; }

        public MethodInfo GetEventTypes { get; }

        public MethodInfo GetAlarmDataSettings { get; }

        public MethodInfo CreateAlarmDefinition { get; }

        public MethodInfo UpdateAlarmDefinition { get; }

        public MethodInfo GetAlarmLines { get; }

        public MethodInfo GetAlarm { get; }

        public MethodInfo UpdateAlarm { get; }

        /// <summary>The library as the Event Server process has it: already loaded, else from the Event Server's own folder.</summary>
        public static EventServerLibrary Load()
        {
            Assembly? assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => string.Equals(a.GetName().Name, AssemblyName, StringComparison.OrdinalIgnoreCase));
            return new EventServerLibrary(assembly ?? Assembly.Load(AssemblyName));
        }

        /// <summary>Makes one of the library's service clients for this address.</summary>
        public ICommunicationObject NewClient(Type client, Uri address)
        {
            object binding = Call(CreateBinding, null, false) ?? throw Missing("a binding from BindingFactory");
            return (ICommunicationObject)Activator.CreateInstance(client, binding, new EndpointAddress(address));
        }

        /// <summary>Calls the method, passing on the exception the call itself threw (a refused token, say) rather than reflection's wrapper.</summary>
        public static object? Call(MethodInfo method, object? target, params object?[] arguments)
        {
            try
            {
                return method.Invoke(target, arguments);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        public static object? Get(object item, string property) => item.GetType().GetProperty(property)?.GetValue(item);

        public static void Set(object item, string property, object? value) =>
            (item.GetType().GetProperty(property) ?? throw Missing(item.GetType().Name + "." + property)).SetValue(item, value);

        private static MethodInfo Method(Type type, string name, params Type[] parameters) =>
            type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static, null, parameters, null)
            ?? throw Missing(type.Name + "." + name + "(" + string.Join(", ", parameters.Select(p => p.Name)) + ")");

        private static PropertyInfo Property(Type type, string name) =>
            type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) ?? throw Missing(type.Name + "." + name);

        private static InvalidOperationException Missing(string what) =>
            new InvalidOperationException("XProtect's " + AssemblyName + " has no " + what + "; this XProtect version is not one the plugin knows.");
    }
}
