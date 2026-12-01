# Sprint 3 de Jorge · Contrato de integración

Las rutas usan el prefijo `/api/v1` y la sesión Bearer actual. La base de la entrega es `712be8e`. La migración `JorgeSprint3Operations` conserva identificadores, historial y especialidades V5. Si una persona figura en dos nóminas vigentes, la migración informa de la ambigüedad y se revierte para que el equipo confirme su módulo.

## Módulo y miembros

| Quién | Método y ruta | Datos y resultado |
| --- | --- | --- |
| Líder verificado | GET `structure/mine` | Estructura, pisos activos, nómina y tareas. Si ya hay módulo, la cuenta sustituta hereda los mismos identificadores. |
| Primer líder | POST `structure/mine` | `{"moduleName":"Bloque A","floorCount":5}` crea los pisos 1 a 5 y una brigada. Una segunda creación devuelve 409. |
| Líder vigente | PUT `structure/mine/floors/{count}` | Ajusta la cantidad. Conserva los pisos retirados para las consultas históricas y rechaza retirar un piso con incidente activo. |
| Brigadista | GET `structure/responder/options` | Devuelve módulos existentes y especialidades. La app añade la opción Ninguno con valor nulo. |
| Brigadista verificado | PUT `structure/responder/mine` | Tras el registro, enviar `{"moduleId":null,"specialty":"Evacuación"}` o un módulo de la lista. |
| Brigadista | GET `structure/responder/mine` | Devuelve `assignment`, `specialty` y `leader`. Una asignación nula significa Ninguno. |
| Líder vigente | GET `structure/mine/available?search=texto` | Busca por usuario o correo entre brigadistas disponibles con especialidad. |
| Líder vigente | PUT o DELETE `structure/mine/members/{userId}` | Incorpora o desvincula. Al quitar al miembro conserva su cuenta, especialidad e historial. |
| SySO/Mantenimiento | GET `brigades`, `brigades/modules/{moduleId}/leader`, `locations/modules` | Datos de consulta para las tarjetas de módulos. |

## Coordinación, órdenes y avisos

`GET` y `PUT coordination/auto` consultan o cambian la preferencia personal del encargado o del líder. El cuerpo de escritura es `{"enabled":true}`. AUTO del encargado se decide al abrir el incidente con cobertura. Al registrar la alerta inicial, la API convoca al líder en la misma solicitud y conserva el reintento si el líder o el canal están temporalmente indisponibles. AUTO del líder se evalúa cuando se registra su convocatoria.

Las siguientes rutas comienzan con `coordination/{incidentId}/`. Solo el coordinador vigente puede registrar acciones operativas. En evaluaciones, órdenes y llamadas, la app genera un UUID `requestId` por acción y reutiliza ese UUID al reintentar.

| Método y ruta | Campos o comportamiento |
| --- | --- |
| POST `evaluations` | `requestId`, `severity` con Leve, Grave o MuyGrave. Se conserva cada evaluación con autor y hora. |
| POST `orders` | `requestId`, `instruction`. Guarda la orden y la entrega en la bandeja del líder vigente del módulo afectado. |
| POST `fire-calls` | `requestId`, `service`, `calledAtUtc`. Registra una llamada realizada por el encargado autenticado. |
| GET `operations` | Gravedad inicial, historial, estado, responsable y hora de cierre, y hora de cierre anticipado del buzón cuando procede. |
| POST `modules/{moduleId}/notify-members` | El líder actual avisa a los miembros de su módulo convocado. El envío manual y AUTO comparten una marca para evitar duplicados. |
| POST `close` | El encargado vigente cierra, incluso tras relevo. Se libera el piso y se registra un aviso general por destinatario, excepto a quien cerró. |
| POST `mailbox/close` | El encargado asignado termina anticipadamente la recepción de sugerencias. Se conserva el cierre formal. |

La bandeja `GET notifications/mine` incluye `message` y `moduleId`. Para avisar desde una convocatoria se usan el `incidentId` y el `moduleId` del aviso, incluida la ampliación a otro módulo. El mensaje identifica el lugar original del incidente. Los tipos nuevos son `incident.order`, `incident.members` e `incident.closed`. Los avisos de cierre contienen únicamente el mensaje general y el identificador del incidente.

## Integración con buzón e informe

La recepción termina en `MailboxClosedAtUtc` cuando se cierra antes, o en `ClosedAtUtc + 6 horas`. El servicio existente de sugerencias valida ese estado al guardar. El servicio existente de informes lo consulta al generar el borrador único. Diana puede conectar las pantallas a estas rutas y Alejandro conserva la implementación del informe, PDF y registro de cuentas.

## Verificación reproducible

En Windows, con .NET 10 y SQL Server LocalDB, ejecutar desde la raíz:

```powershell
$env:UNIVALLE_TEST_SQLSERVER = 'Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true'
dotnet test tests/Univalle.Emergencias.Tests --no-restore -m:1
powershell -NoProfile -ExecutionPolicy RemoteSigned -File scripts/windows/Verificar-Jorge.ps1
```

El ensayo HTTP usa su propia base temporal y comprueba la convocatoria y la lectura tras reiniciar el proceso. Las pruebas de integración cubren el relevo, las dos formas de cierre del buzón, la creación de un solo informe y los destinatarios por módulo.
