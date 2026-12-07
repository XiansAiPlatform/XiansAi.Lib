# Xians.Lib Documentation

Welcome to the Xians.Lib documentation! This library provides robust HTTP and Temporal server connection management with built-in resilience.

## 📚 Documentation

### Getting Started
- **[Getting Started Guide](GettingStarted.md)** - Quick start guide and basic examples

### Configuration
- **[Configuration Guide](Configuration.md)** - Complete configuration reference for HTTP and Temporal services

### Testing
- **[Running tests](../../Xians.Lib.Tests/docs/RUNNING_TESTS.md)** - Default `dotnet test` (excludes RealServer), filters, and optional live-Server tests

### Guides
- **[User Messaging](Messaging.md)** - Respond to users and send proactive notifications
- **[Document Storage](Documents.md)** - Store and query structured data with metadata
- **[HITL Tasks](HITL_Tasks.md)** - Human-in-the-loop workflows for approvals and human input
- **[HTTP Client Guide](HttpClient.md)** - Comprehensive HTTP client usage and best practices
- **[Temporal Client Guide](TemporalClient.md)** - Comprehensive Temporal client usage and best practices
- **[Knowledge Guide](Knowledge.md)** - Store and manage agent knowledge (prompts, configs, docs)
- **[Secret Vault](SecretVault.md)** - Secure key-value secrets with tenant/agent/user scope (builder pattern, CRUD)
- **[Contacts](Contacts.md)** - Email the tenant's notification contacts
- **[Agent-to-Agent (A2A) Communication](A2A.md)** - Enable multi-agent collaboration and workflow orchestration
- **[Caching Guide](Caching.md)** - Improve performance with automatic caching
- **[System-Scoped Agents](SystemScopedAgents.md)** - Multi-tenant agent architecture and tenant isolation
- **[Worker Registration](WorkerRegistration.md)** - Temporal worker setup and management

### Code Examples
- **[HTTP Client Examples](Examples/HttpClientExample.cs)** - Working code examples for HTTP operations
- **[Temporal Client Examples](Examples/TemporalClientExample.cs)** - Working code examples for Temporal operations

## 🎯 Quick Links

### Common Tasks

**Creating an HTTP Client:**
```csharp
var config = new ServerConfiguration
{
    ServerUrl = "https://api.example.com",
    ApiKey = "your-api-key"
};
using var httpService = ServiceFactory.CreateHttpClientService(config);
```

**Creating a Temporal Client:**
```csharp
var config = new TemporalConfiguration
{
    ServerUrl = "localhost:7233",
    Namespace = "default"
};
using var temporalService = ServiceFactory.CreateTemporalClientService(config);
var client = await temporalService.GetClientAsync();
```

## 📖 Table of Contents

1. [Getting Started](GettingStarted.md)
   - Installation
   - Quick Start (HTTP)
   - Quick Start (Temporal)

2. [Configuration](Configuration.md)
   - ServerConfiguration Reference
   - TemporalConfiguration Reference
   - Environment Variables
   - Validation
   - Best Practices

3. [HTTP Client](HttpClient.md)
   - Basic Usage
   - Advanced Features
   - Authentication
   - Error Handling
   - Performance Optimization
   - Thread Safety
   - Best Practices
   - Troubleshooting

4. [Temporal Client](TemporalClient.md)
   - Basic Usage
   - Secure Connections (mTLS)
   - Advanced Features
   - Working with Workflows
   - Error Handling
   - Configuration Best Practices
   - Thread Safety
   - Lifecycle Management
   - Troubleshooting

5. [User Messaging](Messaging.md)
   - Reactive Messaging (Responding to Users)
   - Proactive Messaging (Agent-Initiated)
   - Message Types and Scopes
   - Multi-Tenancy

6. [Document Storage](Documents.md)
   - CRUD Operations
   - Semantic Keys
   - Querying and Filtering
   - TTL and Expiration
   - Use Cases

7. [HITL Tasks](HITL_Tasks.md)
   - Human-in-the-Loop Workflows
   - Task Creation and Waiting
   - Common Patterns (Multi-Stage, Parallel, Conditional)
   - Deterministic Workflow IDs
   - Best Practices

8. [Knowledge](Knowledge.md)
   - What is Knowledge
   - Storing and Retrieving Knowledge
   - Knowledge Types
   - Scoping and Isolation
   - Real-World Examples
   - Best Practices

9. [Secret Vault](SecretVault.md)
   - Builder pattern (TenantScope, AgentScope, UserScope)
   - Create, FetchByKey, List, GetById, Update, Delete
   - Scope semantics and additionalData
   - Best practices and troubleshooting

10. [Agent-to-Agent Communication (A2A)](A2A.md)
   - Quick Start
   - Core Components (A2AClient, A2AMessage, A2AMessageContext)
   - Usage Patterns
   - Limitations (no message history, no Temporal routing)
   - Best Practices
   - Advanced Scenarios
   - Performance and Security

11. [Caching](Caching.md)
    - How Caching Works
    - Configuration Options
    - Performance Impact
    - Auto-Invalidation
    - Troubleshooting

12. [System-Scoped Agents](SystemScopedAgents.md)
    - Multi-Tenant Architecture
    - Tenant Isolation
    - Usage Examples
    - Security Best Practices
    - Troubleshooting

13. [Worker Registration](WorkerRegistration.md)
    - Temporal Worker Setup
    - Task Queue Configuration
    - Worker Lifecycle

14. [Running tests](../../Xians.Lib.Tests/docs/RUNNING_TESTS.md)
    - Default `dotnet test` (unit + mock integration)
    - Opt-in RealServer tests

15. [Examples](Examples/)
   - HTTP Client Examples
   - Temporal Client Examples

## 🔧 Support

For issues and questions:
- Review the relevant guide above
- Check the [Examples](Examples/) directory
- Consult the inline code documentation

## 📝 License

Copyright (c) 99x. All rights reserved.


