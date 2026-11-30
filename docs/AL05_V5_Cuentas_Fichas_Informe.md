# AL V5 — Cuentas, fichas médicas e informe final (parte de Alejandro)

Implementa lo asignado a Alejandro en `Reparto_Implementacion_Pendiente_V5.md` según `Cambios_Acordados_Implementacion_V5.md`.
Migración: `20261129224918_Al05V5AccountsMedicalReports` (ejecutar `dotnet ef database update`).

## 1. Registro e ingreso (RF01)

| Método | Ruta | Uso |
|---|---|---|
| POST | `/api/v1/auth/register` | `{ email, username, password, kind: Comunidad\|Administrativo, role? }` → 202 y envía el código |
| POST | `/api/v1/auth/register/verify` | `{ email, code }` → 200 con sesión (crea la cuenta) |
| POST | `/api/v1/auth/register/resend` | `{ email }` → nuevo código (espera mínima 60 s) |
| POST | `/api/v1/auth/login` | `{ email, password }` — el ingreso es por **correo** |

- Código de 6 dígitos, vence en 15 min, un solo uso, máximo 5 intentos. La cuenta se crea solo al verificar.
- Comunidad: cualquier correo. Administrativo: el correo debe estar en la lista autorizada y con el rol elegido.
- Nombre visible en toda la app: **nombre de usuario** (ya no se pide nombre completo).
- Remitente: en Development, sin `Email:Smtp:Host`, el código se escribe en el registro de la API
  (`[DEV] Código de verificación…`). Cuando el equipo elija remitente se configura `Email:Smtp`
  (`Host`, `Port`, `EnableSsl`, `Username`, `FromAddress`) y la contraseña por variable de entorno `Email__Smtp__Password`. Guía completa y prueba de envío: [AL06_Remitente_Correo.md](AL06_Remitente_Correo.md).

## 2. Correos autorizados (RF02) — SySO/Mantenimiento

`GET/POST /api/v1/authorized-emails`, `GET/PUT/DELETE /api/v1/authorized-emails/{id}` (`?email=` busca).
Cuerpo: `{ email, roles: [...], moduleId?, brigadeId? }`. Solo correos institucionales (`Registration:InstitutionalEmailDomains`).
Si se quita el rol o el correo de una cuenta ya registrada, la cuenta vuelve a Comunidad y se cierran sus sesiones.
Para sustituir a un líder se cambia el correo del registro conservando el vínculo de brigada.

## 3. Estado Activa/Inactiva y eliminación (RF03)

- `PUT /api/v1/auth/me/status` `{ isActive }`: el titular cambia su estado. **Inactiva no bloquea el ingreso.**
- `GET /api/v1/users?status=All|Active|Inactive&role=&email=` (SySO/Mantenimiento).
- `DELETE /api/v1/users/{id}`: solo si la cuenta está Inactiva (si no, 409 `account_not_inactive`). Revoca sesiones y
  autorización, libera el correo y conserva el identificador y el nombre de usuario para el historial.
- Se quitaron crear/editar/reactivar cuentas desde gestión: cada persona se registra.

## 4. Fichas de accidentados (RF10)

| Método | Ruta | Quién |
|---|---|---|
| GET/POST | `/api/v1/incidents/{id}/injury-records` | Médico |
| GET/PUT | `/api/v1/incidents/{id}/injury-records/{recordId}` | Médico |
| GET | `/api/v1/incidents/{id}/injury-summaries` | SySO/Mantenimiento (5 campos) |
| GET | `/api/v1/incidents/{id}/injury-records/{recordId}/document` | Médico (completa) o SySO/Mant (restringida) — datos del PDF |

Campos: Nombre, Carrera (vacío → «No aplica»), Edad (0–120), Nivel de daño (`Leve`, `MedioGrave`, `Grave`),
Lesión, Descripción de lesión, Tipo de atención (`Externa`, `Interna`). La plantilla de ensayo anterior se migró y se eliminó.

## 5. Informe final (RF21)

- Se crea un único borrador por incidente cuando vence el buzón de sugerencias (cierre + 6 h), con un worker y al consultar.
- `GET /api/v1/incident-reports` (fichas: fecha, módulo, piso), `GET /api/v1/incident-reports/{id}` (detalle y datos del PDF),
  `PUT /api/v1/incident-reports/{id}` `{ description, consequences, cause, actionsTaken }`. Solo SySO/Mantenimiento.
- Los datos automáticos (contexto institucional, tipo, ubicación, fechas, informante, involucrados) se leen de sus registros
  y no son editables. Sin bloqueo de 24 horas.

## Pendiente de otros integrantes

- **Diana (móvil):** pantallas de registro y código, cambio Activa/Inactiva en Cuenta, gestión de correos autorizados,
  diseño final de fichas y de la sección Incidentes, y generación de los dos PDF con los endpoints `document` y `incident-reports/{id}`.
  `UserApiClient` ya trae los métodos para listar con filtros, eliminar, correos autorizados y estado propio.
- **Jorge:** cambios de brigadas, módulos y AUTO; puede leer el vínculo módulo/brigada de `AuthorizedEmails`.
- La app móvil recibió solo los ajustes mínimos para compilar: ingreso por correo, nombre de usuario, lista de cuentas
  con filtros/eliminación y la ficha médica con los nuevos campos.

## Verificación

`dotnet test tests/Univalle.Emergencias.Tests` → 68 correctas (incluye SQL Server real con `UNIVALLE_TEST_SQLSERVER`).
`dotnet run --project tests/Univalle.Emergencias.Diana.Checks` → 64 comprobaciones correctas. App Android compila.
