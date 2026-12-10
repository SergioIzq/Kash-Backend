# 🖥️ Backend - Aplicación de Gestión de Gastos

<div align="center">

![CI/CD Pipeline](https://github.com/SergioIzq/Kash-Backend/workflows/CI%2FCD%20Backend%20-%20Docker%20Build%20%26%20Push/badge.svg)
![Docker Image Version](https://img.shields.io/docker/v/sergioizqdev/kash-backend?sort=semver&logo=docker)
![Docker Image Size](https://img.shields.io/docker/image-size/sergioizqdev/kash-backend/latest)
![Docker Pulls](https://img.shields.io/docker/pulls/sergioizqdev/kash-backend)
![.NET Version](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)
![License](https://img.shields.io/github/license/SergioIzq/Kash-Backend)

</div>

---

Este es el backend de la aplicación de gestión económica personal/profesional, diseñado para proporcionar los servicios necesarios para almacenar, consultar, modificar y eliminar información relacionada con **ingresos, gastos, cuentas, personas, clientes, proveedores y más**.

---

## 🌐 Complemento del Frontend

Este backend da soporte a la interfaz alojada en:  
👉 [https://kash.sergioizq.com](https://kash.sergioizq.com)

---

## 🚀 Funcionalidades

El backend expone una API RESTful que cubre los siguientes módulos:

### 📥 Ingresos
- Crear, consultar, actualizar y eliminar ingresos.
- Filtro por fecha, categoría, y palabras clave.

### 💸 Gastos
- Registrar y gestionar gastos.
- Soporte para clasificación por categoría y concepto.

### 🗂️ Categorías
- Módulo CRUD completo para categorías de ingresos y gastos.

### 🧾 Conceptos
- Administración de conceptos personalizados para clasificar movimientos.

### 📊 Resumen Financiero
- Endpoint para obtener resumen de ingresos, gastos y beneficio neto en un rango de fechas.

### 🔄 Traspasos
- Registrar y consultar transferencias de dinero entre cuentas.

### 🏦 Cuentas
- Crear, actualizar y eliminar cuentas bancarias o de caja.
- Consultar todas las cuentas registradas.

### 💳 Formas de Pago
- Añadir y gestionar métodos de pago (efectivo, tarjeta, transferencia, etc.).

### 👤 Personas
- Registrar personas asociadas con tu actividad económica (clientes, proveedores).
- CRUD para gestionar esta información.

### 🧑‍💼 Clientes
- Registrar y gestionar clientes con sus datos detallados.

### 🏭 Proveedores
- Gestión de proveedores con opciones de actualización y eliminación.

---

## 🔧 Tecnologías Utilizadas

- **Nginx junto a VPS** (para el servidor)
- **.net core** (para la API RESTful)
- **Supabase** (base de datos SQL)
- **JWT** (para autenticación y autorización)
- **Swagger** (para documentación de la API)

---

## 📌 Notas

- Este backend requiere de un **frontend** para la interacción del usuario. El frontend está disponible en:  
  👉 [https://kash.sergioizq.com](https://kash.sergioizq.com)
- La **autenticación** se maneja a través de JWT, por lo que es necesario un token válido para acceder a los endpoints protegidos.
- **CORS** está habilitado para permitir que el frontend y el backend se comuniquen sin problemas de restricciones de origen cruzado.

---

## 🗄️ Cambios de esquema MySQL

El esquema se versiona con EF Core en `Kash/Kash.Infrastructure/Persistence/Migrations`. La API aplica las migraciones pendientes al arrancar; se puede desactivar con `Database:ApplyMigrationsOnStartup=false`.

Para crear una migración después de cambiar una entidad o su configuración:

```powershell
dotnet tool restore
dotnet ef migrations add NombreDelCambio --project Kash\Kash.Infrastructure\Kash.Infrastructure.csproj --startup-project Kash\Kash.Infrastructure\Kash.Infrastructure.csproj --context KashDbContext --output-dir Persistence\Migrations
dotnet ef database update --project Kash\Kash.Infrastructure\Kash.Infrastructure.csproj --startup-project Kash\Kash.Infrastructure\Kash.Infrastructure.csproj --context KashDbContext
```

La herramienta carga `ConnectionStrings:DefaultConnection` desde `Kash.Api` (appsettings, User Secrets o variables de entorno). Revisa cada migración generada antes de desplegarla. En producción con varias instancias, desactiva la migración al arrancar y ejecuta `dotnet ef database update` una sola vez como paso del despliegue.

`ExistingSchemaBaseline` es intencionadamente no destructiva: registra como baseline el esquema histórico ya existente. Presupone que las tablas principales de Kash ya están creadas; no es un bootstrap completo para una base de datos vacía. La migración siguiente crea las tablas de funcionalidades recientes si faltan.

Los `schema.sql` de los cambios OpenSpec anteriores se conservan como referencia en [Kash-Workspace](https://github.com/SergioIzq/Kash-Workspace) (`openspec/changes/archive/`); no los ejecutes para actualizar bases. A partir de ahora, las migraciones son la fuente de verdad.

## 🛠️ Instalación y Ejecución

### 1. Clona el repositorio:
```bash
git clone https://github.com/tu-usuario/gestion-gastos-backend.git
