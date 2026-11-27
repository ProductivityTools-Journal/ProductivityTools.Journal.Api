using Microsoft.Extensions.DependencyInjection;
using ProductivityTools.Meetings.Database;
using System;
using System.Collections.Generic;
using System.Text;

namespace ProducvitityTools.Meetings.Commands
{
    public static class Services
    {
        public static IServiceCollection ConfigureServicesCommands(this IServiceCollection services)
        {
            services.AddScoped<IJournalCommands, JournalCommands>();
            services.AddScoped<ITreeCommands, TreeCommands>();
            services.AddScoped<IPermissionCommands, PermissionCommands>();
            services.AddScoped<IPageTaskLinkCommands, PageTaskLinkCommands>();
            services.ConfigureServicesDatabase();
            return services;
        }
    }
}
