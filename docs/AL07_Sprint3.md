# AL07 · Sprint 3 · Alejandro Rojas Espinoza

Parte de Alejandro según la sección 5 de `Evaluacion_Sistema_y_Reparto_Sprint_3.md`. Todos los errores
llegan como `ProblemDetails`: el `title` se puede mostrar tal cual y `extensions.code` sirve para decidir en la app.

Migración nueva: `20261201183554_Al07Sprint3ReferralsMailboxLocations`. Crea `MedicalReferrals`,
`SuggestionMailboxClosures`, `LiveLocations` y `LocationTrackingSettings`, y agrega `IncidentFinalReports.Number`
(los informes que ya existían se numeran por fecha de creación antes de crear el índice único).

---

## 1. Verificación de correo

| Caso | Respuesta |
|---|---|
| Comunidad (`POST /api/v1/auth/register`) | **200 + `LoginResponse`**: la cuenta se crea y queda con la sesión iniciada. **No se envía código.** |
| Administrativo | **202 + `RegistrationPendingResponse`**: se envía el código y la cuenta se crea al verificarlo. |
| Correo autorizado que intenta registrarse como Comunidad | 409 `email_reserved_for_administrative`: ese correo solo sirve para una cuenta Administrativa. |
| Administrativo con correo que no es `@univalle.edu` | 400 `email_not_institutional` |
| Administrativo sin rol / con rol no autorizado | 400 `administrative_role_required` / 403 `role_not_authorized` (el mensaje lista los roles autorizados) |
| Correo o usuario ya usados | 409 `email_already_registered` / `username_taken` |
| Código incorrecto | 400 `invalid_verification_code` ("te quedan N intentos") |
| Intentos agotados (5) | 400 `verification_attempts_exhausted` |
| Código vencido (10 min) | 400 `verification_code_expired` (indica usar "Reenviar código") |
| Reenvío antes de 60 s | 429 `verification_code_resend_too_soon` + `extensions.resendAvailableAtUtc` |

- El código vale una sola vez; al verificar se vuelve a comprobar la autorización del correo.
- En `appsettings.json`: `CodeLifetimeMinutes = 10`, `ResendCooldownSeconds = 60`, `MaxFailedAttempts = 5`. Si la lista de dominios está vacía se usa `univalle.edu`.
- La app móvil ya distingue 200 y 202: con Comunidad guarda la sesión y limpia el formulario. Los errores se muestran en una alerta centrada.

## 2. Correos autorizados y cuentas

- Autorizar un correo exige el dominio `@univalle.edu`, no permite duplicados y solo acepta roles administrativos.
- Si el correo ya pertenece a una cuenta de Comunidad: 409 `email_has_community_account`. Primero hay que marcar esa cuenta como Inactiva y eliminarla; después el correo puede autorizarse.
- **Eliminación masiva** (SySO/Mantenimiento):
  1. `POST /api/v1/users/bulk-delete/preview` con `UserListFilter { status, role, email }`. Devuelve `{ total, eligible, notEligible, message }`.
  2. `POST /api/v1/users/bulk-delete` con `{ filter, confirmedEligible }`. Devuelve `{ deleted, kept, message }`.
  - Solo elimina cuentas **Inactivas** del filtro actual y nunca la del propio usuario.
  - Si el número cambió entre la vista previa y la confirmación: 409 `bulk_delete_changed`. La app debe volver a pedir la vista previa.
  - Revoca sesiones y autorización, y conserva el historial: auditoría `user.bulk-delete` e historial de líderes.

## 3. Selector de sugerencias (corregido)

El error al abrir el selector lo causé yo en el commit AL06 (368b94b): se borró por accidente
`AddScoped<SuggestionService>()` en `Program.cs`. Ya está restaurado. La prueba nueva `ApiCompositionTests`
crea todos los controladores en Development y Production, para que un servicio sin registrar no vuelva a pasar inadvertido.

## 4. PDF de la ficha médica (`NOT FOUND`, corregido)

La app pedía `/api/v1/api/v1/...` porque `Replace("/api/v1/","")` nunca coincidía con las rutas `api/v1/...`.
Ahora `DianaApiClient.Relative(route)` normaliza la ruta.

- El documento sigue protegido: el médico ve la ficha completa y SySO/Mantenimiento ven el resumen autorizado.
- Si la ficha no existe responde 404 con un mensaje claro.

## 5. RF14 · Derivación y contacto médico externo

| Método | Ruta | Quién |
|---|---|---|
| GET | `api/v1/incidents/{id}/injury-records/{recordId}/referrals` | Médico, SySO, Mantenimiento |
| POST | misma ruta | Médico |
| PUT | `.../referrals/{referralId}` | Médico |
| GET | `api/v1/incidents/{id}/medical-referrals` (todas las personas) | Médico, SySO, Mantenimiento |

- Cuerpo `MedicalReferralInput { centerName, responsible, contactedAtUtc?, centerPhone?, notes? }`.
  - Límites: 150 / 150 / 30 / 500 caracteres.
  - La hora de la llamada no puede ser futura ni anterior al inicio del incidente; si se omite, se usa la hora del servidor.
- Solo se aplica a fichas con atención **Externa**. Con atención Interna responde 409 `injury_record_internal_care`.
- Respuesta por persona: `MedicalReferralRecordView { person, derived, contacts[] }`.
- El informe final la incluye como dato de solo lectura en `medicalReferrals`. Auditoría: `medical-referral.create` y `medical-referral.update`.

## 6. RF18 · Seguimiento global durante incendios

| Método | Ruta | Quién |
|---|---|---|
| GET | `api/v1/fire-location/active-incidents` | Cuenta activa con permiso para recibir avisos |
| PUT | `api/v1/fire-location/incidents/{id}/me` | Cuenta activa con permiso para recibir avisos, para un incendio abierto |
| GET | `api/v1/fire-location/map` | Solo SySO/Mantenimiento que esté de turno |

- El rastreo se activa mientras exista al menos un incendio abierto. También cuenta un reporte de Incendio agregado como aporte a un incidente activo de otro tipo.
- La aplicación consulta los incendios activos mientras está abierta. Para cada período continuo pregunta una vez a cada cuenta si desea compartir y después solicita el permiso de ubicación del dispositivo. Rechazarlo no genera un punto.
- El cuerpo del PUT es `ShareLiveLocationRequest { latitude, longitude, accuracyMeters?, capturedAtUtc?, consent, foreground }`. Ambos valores deben ser `true`.
- La aplicación manda cada punto a los incendios activos. La base conserva el último punto por persona e incendio; el mapa agrupa esos datos y muestra un solo punto azul por persona.
- El mapa se actualiza cada cinco segundos. SySO y Mantenimiento pueden abrir la pantalla; la API solo entrega ubicaciones al encargado del turno vigente.
- Al cerrarse el último incendio, la aplicación deja de enviar puntos y el mapa queda vacío. Los últimos puntos se conservan en la base asociados a sus incidentes, pero no se muestran en el mapa cerrado.
- No se calcula un umbral de inactividad ni se muestran puntos rojos. El mapa indica la hora de la última ubicación recibida.
- El mapa usa OpenFreeMap y MapLibre; necesita conexión a internet para cargar el mapa base.
- La solicitud automática llega a la aplicación cuando está abierta. Si estaba cerrada, aparecerá cuando la persona la vuelva a abrir; no hay integración de notificaciones push.
- Las rutas anteriores por incidente y el ajuste del umbral dejaron de exponerse. Los puntos históricos siguen guardados en la tabla existente.

## 7. RF21 · Informe final a las 6 horas o al cerrar el buzón

- `POST api/v1/suggestions/incidents/{id}/close`: cierra antes el buzón. Solo puede hacerlo el SySO o Mantenimiento asignado.
  - "Asignado" significa `Incident.CurrentCoordinatorUserId`. Si el incidente no tiene coordinador, puede cualquiera de esos roles.
  - Otro usuario: 403 `not_assigned_coordinator`. Si el buzón ya estaba cerrado: 409 `mailbox_already_closed`.
- Al cerrar el buzón o al cumplirse las 6 horas desde el cierre formal (el worker revisa cada minuto) se crea **un único** informe con `number` correlativo.
  - No hay duplicados aunque el worker y el cierre coincidan.
  - No hay límite de 24 horas para editar.
- `SuggestionThreadView` agrega `closedEarly`, `mailboxClosedByUsername`, `canCloseMailbox`, `reportId` y `statusMessage`.
- El informe agrega `number`, `mailboxClosedAtUtc`, `mailboxClosedEarly`, `suggestions` (se conservan) y `medicalReferrals`.
- Mientras no exista el cierre formal de RF19 (Jorge), se usa `ClosedAtUtc`.

---

## Para Diana (pantallas)

- **Registro**:
  - Comunidad recibe 200 con sesión, sin pantalla de código.
  - Administrativo recibe 202: mostrar la pantalla de código con un contador de reenvío basado en `resendAvailableAtUtc`.
- **Usuarios**: botón "Eliminar inactivas del filtro". Pedir la vista previa, mostrar el mensaje y confirmar enviando `confirmedEligible`.
- **Sugerencias**: botón "Cerrar buzón" visible solo si `canCloseMailbox`. Mostrar `statusMessage`.
- **Informe y PDF**: número del informe, sugerencias y derivaciones en solo lectura.
- **Ficha Externa**: sección "Derivación" con la lista de llamadas y el formulario.
- **Ubicación**:
  - La app consulta incendios activos, pide permiso por período de incendios y comparte mientras está abierta.
  - El mapa global presenta un punto azul por persona y solo devuelve datos al encargado de turno.
  - Cuando no hay incendios abiertos, el mapa queda vacío y no hay umbral ni puntos rojos.

## Para Jorge

- **RF19**: al registrar el cierre formal, conservar en `CurrentCoordinatorUserId` a quien coordina, porque es quien puede cerrar el buzón.
- **RF18**: revisar el contrato de la sección 6 (rutas y estados) antes de que Diana arme la pantalla.
- **Bases de datos existentes**: la migración `20261129214824_JorgeStructureAndCalloutsV5` se detiene con `THROW 51001` ("revisar modulos o brigadas sin pareja unica vigente") si hay módulos de prueba sin brigada. Pasó en la base `UnivalleEmergenciasDemo` de Alejandro. Hay que corregir esos datos o crear la base de nuevo antes de `dotnet ef database update`.

## Cómo probar

```bash
dotnet test tests/Univalle.Emergencias.Tests
dotnet run --project tests/Univalle.Emergencias.Diana.Checks
```

- Pruebas nuevas: `Al07Sprint3Tests` (RF14, RF21 y RF18), `IdentityTests` (registro, eliminación masiva, correo con cuenta de Comunidad), `ApiCompositionTests` y `SuggestionTests`.
- Con `UNIVALLE_TEST_SQLSERVER` definido también corren las pruebas de SQL Server. Resultado: 82 pruebas y 68 comprobaciones correctas.
- **Pruebas manuales previas** sobre una base nueva (`UnivalleEmergenciasS3`):
  - Lista y cierre del buzón: el testigo recibe 403; SySO cierra y se crea el informe N.º 1.
  - Ficha Externa con derivación: el médico registra, SySO recibe 403 al registrar pero puede leer.
  - Documento PDF de la ficha: 200, y 404 con mensaje claro si no existe.
- **Pendiente de validar manualmente en dispositivos**: abrir la aplicación en dos cuentas, iniciar un incendio, aceptar ubicación en una cuenta, observar el punto azul desde la cuenta encargada del turno y confirmar que el mapa quede vacío al cerrar todos los incendios.
