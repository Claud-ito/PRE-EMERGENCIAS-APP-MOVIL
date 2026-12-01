# AL06 · Remitente del código de verificación por correo

El registro de cuentas (AL05 V5) envía un código de 6 dígitos al correo de la persona. Este documento
explica cómo configurar la cuenta que **envía** ese correo, cómo probarla y cómo resolver fallas.

## 1. Cómo funciona

| Situación | Remitente activo | Qué pasa con el código |
|---|---|---|
| Development y `Email:Smtp:Host` vacío | `LoggingVerificationEmailSender` | Se escribe en el registro de la API: `[DEV] Código de verificación…` |
| `Email:Smtp:Host` con valor (cualquier entorno) | `SmtpVerificationEmailSender` | Se envía por SMTP con texto plano y versión HTML |
| Producción sin SMTP o con datos inválidos | SMTP (mal configurado) | La API responde 503 `email_sender_unavailable` y no crea el código |

Al arrancar, la API escribe en el registro qué remitente usa, sin mostrar la contraseña:

- `Remitente de correo: modo de prueba…` → no hay SMTP; los códigos van al registro.
- `Remitente de correo SMTP: smtp.gmail.com:587 (SSL=sí) desde … con autenticación.` → listo.
- `Remitente de correo sin configurar; el registro responderá 503. …` → el mensaje indica qué falta.

Solo se admite STARTTLS (puerto **587**, `EnableSsl=true`). El puerto 465 (SSL implícito) no funciona
con el cliente SMTP de .NET y se rechaza en la validación.

## 2. Variables de configuración

Todas viven en la sección `Email:Smtp`. En `appsettings.json` quedan vacías: los valores reales se
pasan por variables de entorno (doble guion bajo `__` en lugar de `:`).

| Variable | Ejemplo | Notas |
|---|---|---|
| `Email__Smtp__Host` | `smtp.gmail.com` | Vacío = modo DEV (solo en Development) |
| `Email__Smtp__Port` | `587` | Por defecto 587 |
| `Email__Smtp__EnableSsl` | `true` | STARTTLS; por defecto `true` |
| `Email__Smtp__Username` | `cuenta@gmail.com` | Usuario de autenticación SMTP |
| `Email__Smtp__Password` | *(secreto)* | Nunca en el repositorio ni en `appsettings.json` |
| `Email__Smtp__FromAddress` | `cuenta@gmail.com` | Dirección que ve el destinatario |
| `Email__Smtp__FromName` | `UNIVALLE Emergencias` | Nombre visible |
| `Email__Smtp__TimeoutSeconds` | `20` | Entre 1 y 120 |

La plantilla completa está en [`.env.example`](../.env.example).

## 3. Opción recomendada: Gmail con contraseña de aplicación

Gmail no acepta la contraseña normal de la cuenta por SMTP; hace falta una **contraseña de aplicación**.

1. Usa una cuenta de Gmail dedicada al proyecto (por ejemplo, una cuenta del equipo), no la personal.
2. Entra a <https://myaccount.google.com/security> y activa la **Verificación en 2 pasos**.
3. Abre <https://myaccount.google.com/apppasswords>, escribe un nombre (p. ej. `UNIVALLE Emergencias API`)
   y pulsa **Crear**. Google muestra 16 letras: cópialas sin espacios. Solo se muestran una vez.
4. Guarda los valores como se explica en la sección 4.

Límites de Gmail: unos 500 destinatarios por día en cuentas gratuitas, suficiente para el proyecto.

### Otros proveedores

| Proveedor | Host | Puerto | Usuario | Contraseña |
|---|---|---|---|---|
| Outlook / Microsoft 365 | `smtp.office365.com` | 587 | correo completo | contraseña de aplicación o la de la cuenta si la organización permite SMTP AUTH |
| Brevo (ex Sendinblue) | `smtp-relay.brevo.com` | 587 | login SMTP del panel | clave SMTP del panel; el remitente debe estar verificado |
| Correo institucional | el que indique TI de la universidad | 587 | lo que indique TI | lo que indique TI |

## 4. Dónde poner los valores

### macOS (este equipo)

`scripts/mac/run-api.sh` carga `.env.mac.local`, que está en `.gitignore`. Ese archivo ya tiene un
bloque comentado al final: quita el `#` de cada línea `export Email__Smtp__…` y completa la cuenta y la
contraseña de aplicación. Luego reinicia la API.

### Windows

PowerShell, solo para la ventana actual:

```powershell
$env:Email__Smtp__Host = "smtp.gmail.com"
$env:Email__Smtp__Username = "cuenta@gmail.com"
$env:Email__Smtp__Password = "contraseña-de-aplicación"
$env:Email__Smtp__FromAddress = "cuenta@gmail.com"
dotnet run --project src/Univalle.Emergencias.Api
```

Para que queden guardadas usa `setx Email__Smtp__Host "smtp.gmail.com"` (y así con cada una) y abre
una terminal nueva. Otra opción es `dotnet user-secrets` en el proyecto de la API:

```powershell
dotnet user-secrets --project src/Univalle.Emergencias.Api set "Email:Smtp:Password" "contraseña-de-aplicación"
```

### Servidor / producción

Define las mismas variables de entorno en el servicio (systemd, IIS, Docker `-e`, App Service). En
producción el remitente SMTP es obligatorio: sin él, el registro devuelve 503.

## 5. Probar el envío sin la aplicación móvil

La API tiene un comando que envía un código de muestra (`123456`) y termina:

```bash
scripts/mac/test-email.sh destinatario@dominio
```

Equivale a:

```bash
dotnet run --project src/Univalle.Emergencias.Api -- --send-test-email destinatario@dominio
```

Resultados:

- `Correo de prueba enviado a …` (código de salida 0) → revisa la bandeja de entrada y la carpeta Spam.
- `No hay remitente SMTP configurado…` (1) → faltan las variables `Email__Smtp__*`.
- `No se pudo enviar: …` y `Detalle: …` (1) → ver la sección 6.

Después, prueba el flujo completo: registra una cuenta desde la app con un correo autorizado y
verifica que el código llega.

## 6. Problemas frecuentes

| Mensaje / síntoma | Causa probable | Solución |
|---|---|---|
| `5.7.0 Authentication Required` o `535 5.7.8 Username and Password not accepted` | Se usó la contraseña normal o la de aplicación está mal copiada | Genera otra contraseña de aplicación y pégala sin espacios |
| `Falta Email:Smtp:Password` | `Username` tiene valor pero la contraseña no se cargó | Verifica que la línea no siga comentada y que reiniciaste la API |
| `Usa el puerto 587 con EnableSsl=true; el 465 no es compatible.` | Configuración de SSL implícito | Usa el puerto 587 con `EnableSsl=true` |
| Tiempo de espera agotado | Red que bloquea el puerto 587 (algunas redes de campus) | Prueba con otra red o pide a TI habilitar el 587 |
| El correo llega a Spam | Cuenta nueva o remitente sin reputación | Marca "No es spam"; en producción usa un dominio propio con SPF/DKIM |
| `FromAddress` distinto de la cuenta | Gmail reescribe el remitente | Usa la misma dirección en `Username` y `FromAddress` |

## 7. Seguridad

- La contraseña solo vive en variables de entorno, `.env.mac.local` o user-secrets; nunca en Git.
- El registro de arranque y los errores muestran host, puerto y remitente, pero nunca la contraseña.
- Si una contraseña de aplicación se filtra, revócala en <https://myaccount.google.com/apppasswords>
  y crea otra.
