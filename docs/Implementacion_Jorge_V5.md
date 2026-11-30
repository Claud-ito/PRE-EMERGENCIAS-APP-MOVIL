# Implementación de Jorge · Sprint 0 V5

**29 de noviembre de 2026.** La rama local empezó limpia en `feature/jorge-turnos-auto`, commit `464d728`. Se contrastaron el reparto, los cambios acordados y RF04, RF05, RF09 y RF13 de la hoja *Product Backlog*. La referencia histórica `4635b324` identifica la especificación. La implementación parte de la rama local.

## Estado inicial

La API ASP.NET Core y la app MAUI compartían DTO en `Univalle.Emergencias.Contracts`. El backend ya tenía cuentas y sesiones, catálogo de ubicaciones, historial de asignaciones, horarios, excepciones, relevo por aceptación, avisos persistentes y un trabajador que recuperaba vencimientos de SQL Server. La rama permitía crear módulos y brigadas por separado, desactivar ubicaciones y asignar una brigada a varios módulos. La convocatoria tenía una sola clave por incidente y el interruptor podía cancelar plazos previos. La convocatoria manual estaba en Turnos y la pantalla de incidentes tenía un botón de actualización.

## RF04 y RF05 · Estructura institucional

1. SySO o Mantenimiento registra el correo del primer líder con `PUT /api/v1/structure/authorizations/{code}`. El código identifica la autorización y se reserva un identificador de módulo. Los dominios permitidos los configura la institución en `Registration:InstitutionalEmailDomains`. Si faltan, la operación responde 503.
2. La API cruza la autorización con una sesión activa, el rol de líder y el correo confirmado de la cuenta. `GET /api/v1/structure/mine` devuelve el código reservado, estructura, pisos, integrantes oficiales y tareas por especialidad. Antes de confirmar o después de perder el vínculo responde 403.
3. Desde **Catálogos y atención → Mi brigada** el líder indica nombre de módulo, pisos y nombre de brigada. `POST /api/v1/structure/mine` guarda la estructura, la asignación y su auditoría en una transacción. La API obtiene el módulo de la autorización. Una segunda alta responde 409. Las ubicaciones existentes admiten edición de sus datos descriptivos. La API carece de rutas de baja, reactivación y eliminación de módulos y pisos.
4. `Brigades.ModuleId` es una FK obligatoria y única a `LocationModules`. La creación conjunta en la API asegura que el módulo nazca con su brigada. SQL rechaza una segunda brigada para ese módulo. La tabla de intervalos conserva las asignaciones históricas y restringe a una por brigada y módulo mientras esté abierta.
5. SySO y Mantenimiento pueden reemplazar la nómina oficial mediante `PUT /api/v1/brigades/{id}/members`. El cuerpo es la lista completa de cuentas y especialidades. El backend comprueba el rol del operador, los integrantes activos, las especialidades y los duplicados. Los líderes disponen de consulta. Los brigadistas carecen de una operación de autoasignación.
6. Para sustituir un líder, administración actualiza el correo sobre el mismo código. El líder saliente pierde acceso por el vínculo aunque tenga una sesión anterior. La cuenta sustituta requiere su rol y su correo confirmado. Se conservan los ID de brigada, módulo, pisos, integrantes e incidentes. Los intervalos cerrados y las convocatorias guardan sus propios datos históricos. La eliminación de una cuenta carece de cascada hacia esta estructura.

### Integración con main · 30 de noviembre

- El registro administrativo de Alejandro (`AuthorizedEmails`) es la fuente de correos, roles y vínculos. El código de un solo uso establece `EmailVerifiedAtUtc` y registra el relevo en el historial de brigada dentro de la transacción. El estado personal Inactiva conserva los permisos de la cuenta hasta su eliminación según RF03.
- Desde Usuarios, SySO o Mantenimiento puede autorizar el rol de líder antes de que exista el módulo. Tras verificar su correo, el primer líder registra el código, el módulo, sus pisos y la brigada desde Mi brigada. Para sustituirlo se edita el registro oficial conservando el vínculo. La ruta por código también actualiza ese mismo registro. Los dominios institucionales se configuran en `Registration:InstitutionalEmailDomains`.
- La tarjeta de incidentes conserva los aportes, relevos, fichas e informes de main. El estado inicial corresponde al módulo original y cada ampliación se muestra por separado. Los registros de convocatoria y de preferencia AUTO incluyen la auditoría de Said.
- La migración `IntegrateAuthorizedModuleLeaders` integra las reservas de código anteriores y los vínculos administrativos, y conserva las tablas históricas. Se comprueba en LocalDB temporal. El remitente de códigos institucionales se configura en el entorno de despliegue.

En la verificación de esta fusión pasaron las 70 pruebas con SQLite y SQL Server LocalDB y las 68 comprobaciones HTTP y de modelo. La solución compiló para Android y Windows. El ensayo HTTP conservó el plazo al reiniciar la API y emitió una convocatoria al líder a los 120,94 segundos.

## RF09 y RF13 · Coordinación

- Los turnos se resuelven en hora de Bolivia. SySO gestiona lunes, miércoles y viernes. Mantenimiento gestiona martes, jueves, sábado y domingo. Los horarios laborales, excepciones por fecha, huecos, solapamientos y relevo por aceptación conservan sus servicios anteriores.
- La transacción del primer reporte guarda el coordinador, el instante UTC y el estado de AUTO. Con cobertura y AUTO encendido, el vencimiento es el instante del reporte más 120 segundos. Al registrar la notificación inicial se guarda ese instante como primera lectura. La confirmación de entrega al dispositivo es independiente. Con AUTO apagado la lectura y la convocatoria siguen siendo manuales.
- Un aporte adicional, un cambio del interruptor o la apertura de la tarjeta mantienen la decisión inicial. El trabajador revisa los vencimientos persistidos cada segundo. La ejecución puede producirse después del límite según el ciclo del trabajador y la disponibilidad de la base o del líder. Si falta líder, el plazo sigue pendiente mientras el incidente esté activo.
- La tarjeta de **Mis incidentes** se actualiza cada cinco segundos mientras está visible. Desde ella se registra la convocatoria manual. Una convocatoria inicial registrada deshabilita el botón y habilita la ampliación a otros módulos. En **Turnos** permanecen el interruptor, las excepciones y el relevo.
- Manual y AUTO reservan el mismo incidente mediante su token de concurrencia y escriben la convocatoria y la notificación persistente en una transacción. La clave es `(IncidentId, ModuleId)`. Una ampliación requiere la convocatoria original y el coordinador vigente. La API resuelve la brigada de cada destino y conserva el módulo inicial del incidente.
- Cada registro guarda módulo, brigada, líder destinatario, coordinador responsable, canal y fecha UTC. La marca `SenderUserId` queda vacía en AUTO para identificar la ejecución por el sistema. El líder vigente ve las convocatorias en **Mi brigada** y puede avisar una vez a cada especialidad. Se guardan responsable, fecha y resultado (*Avisos registrados* o *Sin integrantes*). La entrega física se confirma separadamente en el buzón. El coordinador puede consultar los resultados por API.

## Migración y datos anteriores

EF generó `20261129214824_JorgeStructureAndCalloutsV5` con diseñador y snapshot. Se añadió una comprobación previa al cambio de claves y el traspaso de los vínculos. La migración obtiene la pareja vigente de cada brigada, recupera el módulo original de cada convocatoria y busca la asignación válida en el instante del envío. Conserva tablas e identificadores históricos. Un responsable AUTO antiguo sin evidencia de autor queda sin completar.

Si hay módulos sin pareja, brigadas con varias asignaciones vigentes o convocatorias históricas sin una correspondencia única, la migración aborta en su transacción. El equipo debe establecer las parejas oficiales y documentar los intervalos antes de reintentar. Una prueba en LocalDB reproduce un vínculo ambiguo, verifica que sigue aplicada la migración anterior y comprueba los ID tras corregir los datos de ensayo.

La migración se aplicó a **UnivalleEmergenciasSa00Dev** en la instancia local **MSSQLLocalDB**. Antes de aplicarla, la consulta de control encontró 0 módulos, 0 brigadas y 0 convocatorias. Las pruebas con datos se ejecutaron en bases independientes.

## Reproducción en Windows

Desde la raíz del repositorio, con .NET 10, los workloads MAUI y LocalDB disponibles:

```powershell
dotnet restore
dotnet build src/Univalle.Emergencias.Api --no-restore -m:1
dotnet build PRE-EMERGENCIAS-APP-MOVIL.slnx --no-restore -m:1 "-p:JavaSdkDirectory=$env:USERPROFILE\.jdks\jbr-21.0.11" "-p:AndroidSdkDirectory=$env:LOCALAPPDATA\Android\Sdk" -p:RunAnalyzers=true
$env:UNIVALLE_TEST_SQLSERVER = 'Server=(localdb)\MSSQLLocalDB;Integrated Security=True;TrustServerCertificate=True'
dotnet test tests/Univalle.Emergencias.Tests --no-restore -m:1
dotnet run --project tests/Univalle.Emergencias.Diana.Checks --no-restore
powershell -NoProfile -ExecutionPolicy RemoteSigned -File scripts/windows/Verificar-Jorge.ps1
```

Para aplicar el esquema en otra base de desarrollo, revisar primero sus parejas vigentes, seleccionar la conexión local y ejecutar `dotnet ef database update --project src/Univalle.Emergencias.Api`. El esquema se generó con `dotnet ef migrations add JorgeStructureAndCalloutsV5 --project src/Univalle.Emergencias.Api --output-dir Data/Migrations`. Para probar interactivamente, usar [Jorge_V5.http](Jorge_V5.http) con sesiones propias del entorno y una cobertura vigente.

## Evidencia de la rama de Jorge antes de integrar main

| Comprobación | Resultado |
| --- | --- |
| Backend .NET 10 | Compilación Debug y Release correcta |
| Solución con analizadores | Android y Windows compilados con JDK 21. El JDK 25 de Android Studio produjo XA0030 y la detección automática inicial produjo XA5300. Se resolvió usando el JDK 21 instalado. |
| xUnit con SQLite y SQL Server | 55 aprobadas, 0 fallidas y 0 omitidas, incluyendo carrera real entre AUTO y manual, sustitución y borrado de cuenta, tres módulos con destinatarios distintos y migración con datos heredados |
| Controles HTTP y modelo EF | 68 comprobaciones correctas, incluido el modelo sin cambios pendientes |
| Ensayo HTTP con reinicio | OpenAPI, autenticación, alta conjunta, lectura automática y un único aviso al líder tras reiniciar la API. Dos ejecuciones desde el reporte dieron 122,01 y 120,76 segundos. |
| Aplicación móvil | Compilación de los dos destinos del host Windows. La navegación en dispositivo y el flujo de códigos institucionales requieren verificación integrada. iOS requiere un host macOS. |

Las pruebas anteriores que exigían desactivar ubicaciones o brigadas, compartir brigadas entre módulos y cancelar plazos al apagar AUTO se adaptaron a RF04, RF05 y RF09 V5. Se mantienen comprobaciones de consulta, historial, cuentas inactivas, permisos, claves y especialidades inválidas.

## Archivos de la entrega local

### Nuevos

- `PRE-EMERGENCIAS-APP-MOVIL/Diana/LeaderStructurePage.cs`
- `docs/Implementacion_Jorge_V5.md`
- `docs/Jorge_V5.http`
- `src/Univalle.Emergencias.Api/Coordination/SpecialtiesController.cs`
- `src/Univalle.Emergencias.Api/Data/Migrations/20261129214824_JorgeStructureAndCalloutsV5.Designer.cs`
- `src/Univalle.Emergencias.Api/Data/Migrations/20261129214824_JorgeStructureAndCalloutsV5.cs`
- `src/Univalle.Emergencias.Api/Diana/BrigadeAssignmentHistory.cs`
- `src/Univalle.Emergencias.Api/Diana/ModuleStructureController.cs`
- `src/Univalle.Emergencias.Api/Identity/ConfirmedBrigadeLeader.cs`

### Modificados

- `PRE-EMERGENCIAS-APP-MOVIL/AppShell.xaml.cs`
- `PRE-EMERGENCIAS-APP-MOVIL/Coordination/InboxPage.cs`
- `PRE-EMERGENCIAS-APP-MOVIL/Coordination/TurnPage.cs`
- `PRE-EMERGENCIAS-APP-MOVIL/Diana/BrigadesPage.cs`
- `PRE-EMERGENCIAS-APP-MOVIL/Diana/DianaMenuPage.cs`
- `PRE-EMERGENCIAS-APP-MOVIL/Diana/DianaMobileRegistration.cs`
- `PRE-EMERGENCIAS-APP-MOVIL/Diana/DianaPage.cs`
- `PRE-EMERGENCIAS-APP-MOVIL/Diana/LocationsPage.cs`
- `PRE-EMERGENCIAS-APP-MOVIL/Incidents/CoordinatedIncidentsPage.xaml`
- `PRE-EMERGENCIAS-APP-MOVIL/Incidents/CoordinatedIncidentsPage.xaml.cs`
- `README.md`
- `docs/DIANA_Entrega_Hoy.md`
- `docs/DIANA_Integracion.md`
- `docs/evidencias/JO00-JO05.md`
- `scripts/windows/Verificar-Jorge.ps1`
- `src/Univalle.Emergencias.Api/Coordination/CalloutService.cs`
- `src/Univalle.Emergencias.Api/Coordination/CoordinationController.cs`
- `src/Univalle.Emergencias.Api/Coordination/CoordinationModel.cs`
- `src/Univalle.Emergencias.Api/Data/AppDbContext.cs`
- `src/Univalle.Emergencias.Api/Data/Migrations/AppDbContextModelSnapshot.cs`
- `src/Univalle.Emergencias.Api/Diana/BrigadeLeaderLookup.cs`
- `src/Univalle.Emergencias.Api/Diana/BrigadesController.cs`
- `src/Univalle.Emergencias.Api/Diana/DianaEntities.cs`
- `src/Univalle.Emergencias.Api/Diana/DianaModel.cs`
- `src/Univalle.Emergencias.Api/Diana/DianaRegistration.cs`
- `src/Univalle.Emergencias.Api/Diana/LocationsController.cs`
- `src/Univalle.Emergencias.Api/Identity/AccountControllers.cs`
- `src/Univalle.Emergencias.Api/Identity/BrigadeUserDirectory.cs`
- `src/Univalle.Emergencias.Api/Identity/IdentityEntities.cs`
- `src/Univalle.Emergencias.Api/Incidents/IncidentEntities.cs`
- `src/Univalle.Emergencias.Api/Incidents/IncidentReportService.cs`
- `src/Univalle.Emergencias.Api/Notifications/PersistentNotificationSender.cs`
- `src/Univalle.Emergencias.Contracts/Diana/CatalogContracts.cs`
- `src/Univalle.Emergencias.Contracts/Turns/CoordinationContracts.cs`
- `tests/Univalle.Emergencias.Diana.Checks/Program.cs`
- `tests/Univalle.Emergencias.Tests/DianaBrigadeTests.cs`
- `tests/Univalle.Emergencias.Tests/DianaPersistenceTests.cs`
- `tests/Univalle.Emergencias.Tests/JorgeCoordinationTests.cs`
