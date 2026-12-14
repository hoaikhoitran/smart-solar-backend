# SmartSolar Backend

## 1. Project Overview

SmartSolar Backend is the server-side application of the Smart Solar Installation, Monitoring and Maintenance Platform, developed as a Software Engineering Capstone Project.

The application provides RESTful APIs and manages the business logic, authentication, authorization, data persistence and external service integrations for the Web and Mobile applications.

The system supports five user roles: Customer, Technician, Sales, Manager and Admin.

### Main Features

- Preliminary solar assessment and energy simulation.
- Survey scheduling and technician assignment.
- Quotation, digital contract signing and installment payments.
- Installation management and customer acceptance.
- Equipment warranty, repair and replacement services.
- Disaster protection and warranty extension packages.
- IoT monitoring and AI-assisted consultation.

### Technology Stack

| Technology | Purpose |
|---|---|
| ASP.NET Core 8 | Backend framework |
| Entity Framework Core | Object-relational mapping |
| PostgreSQL | Relational database |
| Redis | Caching |
| RabbitMQ | Asynchronous messaging |
| SignalR | Real-time notifications |
| Python & FastAPI | RAG service |
| AWS S3 | File and document storage |
| PayOS | Online payment integration |
| PVGIS & NASA POWER | Solar energy and environmental data |
| Docker | Containerization |
| Caddy | HTTPS reverse proxy |

## 2. Source Code Structure

```text
smart-solar-backend/
├── src/
│   ├── SmartSolar.Api/
│   ├── SmartSolar.Modules/
│   ├── SmartSolar.Infrastructure/
│   └── SmartSolar.RagService/
├── tests/
│   └── SmartSolar.Tests/
├── guides/
├── Dockerfile
├── docker-compose.yml
├── docker-compose.pull.yml
├── .env.example
└── README.md
```

| Directory | Description |
|---|---|
| SmartSolar.Api | API controllers, middleware, authentication and background services |
| SmartSolar.Modules | Business modules, application logic and business rules |
| SmartSolar.Infrastructure | Database persistence, migrations and external service integrations |
| SmartSolar.RagService | Document processing, knowledge retrieval and AI response generation |
| SmartSolar.Tests | Unit, integration and end-to-end tests |
| guides | Technical documentation and deployment guides |

The main Backend application follows a modular monolith architecture. The RAG service runs as a separate internal service that communicates with the Backend API.

## 3. Environment Configuration

The `.env.example` file provides the environment configuration template.

Create a local environment file:

```bash
cp .env.example .env
```

Configure the required environment variables before starting the application.

### Database and Authentication

| Variable | Description |
|---|---|
| `ConnectionStrings__DefaultConnection` | PostgreSQL connection string |
| `Jwt__Issuer` | JWT token issuer |
| `Jwt__Audience` | JWT token audience |
| `Jwt__SigningKey` | JWT signing secret |

### Redis and RabbitMQ

| Variable | Description |
|---|---|
| `Redis__Enabled` | Enable Redis caching |
| `Redis__ConnectionString` | Redis connection string |
| `RabbitMq__Enabled` | Enable RabbitMQ messaging |
| `RabbitMq__Host` | RabbitMQ hostname |
| `RabbitMq__Port` | RabbitMQ port |
| `RabbitMq__Username` | RabbitMQ username |
| `RabbitMq__Password` | RabbitMQ password |

### External Services

| Variable | Description |
|---|---|
| `Storage__DefaultBucket` | Default file storage bucket |
| `Storage__S3__Region` | AWS region |
| `Storage__S3__AccessKeyId` | AWS access key |
| `Storage__S3__SecretAccessKey` | AWS secret key |
| `Providers__PayOS__Enabled` | Enable online payment integration |
| `Providers__PayOS__ClientId` | PayOS client ID |
| `Providers__PayOS__ApiKey` | PayOS API key |
| `Providers__PayOS__ChecksumKey` | PayOS checksum key |

### RAG and Real-time Communication

| Variable | Description |
|---|---|
| `Rag__Enabled` | Enable RAG integration |
| `Rag__ServiceBaseUrl` | Internal RAG service URL |
| `Rag__ServiceSharedSecret` | Backend-to-RAG authentication secret |
| `RAG_SHARED_SECRET` | Corresponding RAG service authentication secret |
| `RAG_DATABASE_URL` | RAG database connection |
| `RAG_LLM_PROVIDER` | Language model provider |
| `RAG_LLM_MODEL` | Language model name |
| `RAG_LLM_API_KEY` | Language model API key |
| `RAG_EMBEDDING_PROVIDER` | Embedding provider |
| `RAG_EMBEDDING_API_KEY` | Embedding API key |
| `REALTIME_ENABLED` | Enable SignalR notifications |

Refer to `.env.example` for the complete configuration.

Production credentials, API keys and database connection strings must be configured separately and must not be committed to the source code repository.

## 4. Deployment Instructions

### 4.1. Prerequisites

- .NET 8 SDK
- Docker
- Docker Compose
- PostgreSQL database
- Required external service credentials

### 4.2. Database Setup

Create a PostgreSQL database and configure `ConnectionStrings__DefaultConnection` in the environment file.

Apply the Entity Framework Core migrations included in the source code to initialize the complete application database schema.

The separately submitted SQL schema represents the active business tables for academic documentation. Full application deployment requires the complete migration-managed database schema.

### 4.3. Local Deployment

Navigate to the Backend source code directory:

```bash
cd smart-solar-backend
cp .env.example .env
```

Configure the environment variables, then build and start the services:

```bash
docker compose up -d --build
```

To start the application with the RAG service:

```bash
docker compose --profile rag up -d --build
```

Check container status:

```bash
docker compose ps
```

View Backend logs:

```bash
docker compose logs -f api
```

### 4.4. API Access

| Service | URL |
|---|---|
| Backend API | http://localhost:8080 |
| Swagger UI | http://localhost:8080/swagger |
| Health Check | http://localhost:8080/health/ready |
| RabbitMQ Management | http://localhost:15672 |

### 4.5. Production Deployment

The production Backend is deployed on an Ubuntu VPS using Docker Compose, with Caddy providing HTTPS reverse proxy services.

Configure the required environment variables and container image tags before deployment.

Pull the configured container images:

```bash
docker compose -f docker-compose.pull.yml \
  --profile rag-cloud --profile tls pull
```

Start the production services:

```bash
docker compose -f docker-compose.pull.yml \
  --profile rag-cloud --profile tls up -d
```

Verify application readiness:

```bash
curl -i http://localhost:8080/health/ready
```

### Production Endpoints

- Backend API: https://160-187-1-242.sslip.io
- Swagger UI: https://160-187-1-242.sslip.io/swagger
- Health Check: https://160-187-1-242.sslip.io/health/ready

### Source Code Repository

https://github.com/hoaikhoitran/smart-solar-backend
