# Conciliación nocturna de cancelaciones SAT

El ejecutable de .NET 10 consulta el SAT y guarda el resultado en la misma base PostgreSQL de IDOneApi. El worker de IDOneApi entrega el informe con Mailgun. La unidad de trabajo es una fecha programada en Ciudad de México. Las horas de cada consulta son reales, incluso al recuperar fechas pasadas.

## Alcance

La primera ejecución incluye el rezago desde el 1 de enero de 2026 a las 00:00 de Ciudad de México. El criterio usa el alta original de la factura. Selecciona facturas canceladas en IDOne, CFDI con solicitud o rechazo local e historial de solicitudes. El selector de esta fase vive en `SatReconciliation/Candidates.cs`. La [conciliación del inventario fiscal de la fase 2](FiscalInventory/README.md) descarga los CFDI de ingreso y egreso emitidos y recibidos, incluidos los timbrados fuera de IDOne.

La consulta pública del SAT usa el UUID, los RFC, el total y los últimos ocho caracteres del sello. Fiscally ofrece `EstatusCancelacion` con estado, código, cancelabilidad y situación de la solicitud, mediante el PAC configurado. Aquí se usa exclusivamente la operación SOAP `Consulta` contrastada en la auditoría. No requiere certificados privados. Solo una respuesta exitosa para el UUID todavía asociado puede actualizar la observación. Una solicitud conserva el estado comercial. Ante `Vigente` con `Solicitud rechazada`, la conciliación marca el CFDI como rechazado y reactiva las facturas canceladas previamente. Recupera el estado pagado o aprobado si consta en la última auditoría de cancelación. Si el SAT confirma `Cancelado`, concilia el CFDI y cancela comercialmente la factura al verificar todos sus CFDI de la misma empresa. Ambos cambios quedan en `audits` y conservan el acuse. La regla de anticipos sigue en IDOneApi.

Cada consulta fallida registra el intento y conserva la última observación válida. Cada caso y su resultado para el informe quedan juntos en una transacción corta. Un bloqueo de sesión en PostgreSQL excluye las corridas simultáneas. La terminación de una sesión libera el bloqueo. Al reanudar, se omiten los casos ya guardados para esa fecha. La finalización y la entrada de Delayed Job se confirman juntas.

## Prerrequisitos y configuración

1. Desplegar primero IDOneApi con el job Ruby y las migraciones `20261218090000`, `20261221090000` y `20261222090000`. En una instalación que aplique migraciones manualmente, ejecutar `bundle exec rails db:migrate` y verificar con `bundle exec rails db:migrate:status`. Mantener activo el proceso existente `worker: rake jobs:work`. Desplegar también IDOneApp para mostrar el botón **Requieren seguimiento** y los filtros de cancelación.
2. En la aplicación del job configurar `ALUSA_CONNECTION_STRING` en formato Npgsql con TLS contra esa misma base. El usuario necesita lectura del origen, escritura en las tablas de informes y sus secuencias, actualización de los campos SAT y del estado local de CFDI y facturas comerciales e inserción de auditorías y trabajos. Para conexiones por contraseña sin Kerberos se puede usar `GSS Encryption Mode=Disable` manteniendo TLS.
3. Cada sucursal de ALUSA (empresa hija de la matriz 1) recibe un mensaje por fecha, incluso en días sin casos. IDOneApi lee el destinatario de `company.taxpayer.email`, el mismo remitente predeterminado de sus facturas, y añade a `manolo@itia.mx` en CC. Verificar `mailgun_enable=1`, `mailgun_api_key` y `mailgun_domain`. Las entregas se identifican por empresa, incluso cuando dos sucursales comparten buzón. Un correo de facturación ausente o inválido requiere corregir la ficha de esa sucursal. La migración recupera el ID de la sucursal en casos históricos pendientes si coinciden la factura y el nombre de empresa guardado. Revisar cualquier caso histórico que permanezca sin identificar antes de distribuir ese informe.
4. El siguiente procedimiento utiliza una aplicación Heroku **dedicada** con stack container. Definir `SAT_JOB_APP` como su nombre real. El job y el programador requieren su propio despliegue y activación.

## Construcción y programación

Desde la raíz de IDOneExtensions, para una ejecución local con las variables del entorno configuradas:

```sh
dotnet run --project Billing/SatReconciliation
```

Para publicar la imagen cuando se autorice el despliegue:

```sh
heroku container:login
docker buildx build --platform linux/amd64 --provenance=false --sbom=false \
  --output type=registry,oci-mediatypes=false \
  -f Billing/SatReconciliation/Dockerfile -t "registry.heroku.com/$SAT_JOB_APP/web" .
heroku container:release web -a "$SAT_JOB_APP"
heroku ps:scale web=0 -a "$SAT_JOB_APP"
heroku run -x -a "$SAT_JOB_APP" /app/bin/run-sat-reconciliation
```

Configurar **un solo trigger** en el programador elegido:

| Programador | Frecuencia | Hora o cron | Zona | Comando |
|---|---|---|---|---|
| Advanced Scheduler, como SYSCOM | Diaria | `0 3 * * *` | `America/Mexico_City` | `/app/bin/run-sat-reconciliation` |
| Heroku Scheduler básico | Daily | `09:00` | UTC (equivale actualmente a las 03:00 en CDMX) | `/app/bin/run-sat-reconciliation` |

Abrir el complemento de la aplicación, registrar el comando, guardar y revisar la próxima ejecución. En el programador básico, revisar la equivalencia UTC si cambia el huso oficial. Registrar release, identificador de trigger, zona y siguiente horario. Confirmar al día siguiente un dyno de origen programado con salida cero, su informe terminado y la aceptación del mensaje en Mailgun.

## Recuperación y verificación

La ejecución ordinaria calcula la última fecha cuyo horario de las 03:00 ya pasó. A partir del primer informe, recupera las fechas omitidas en orden. En una primera ejecución tardía se puede fijar la fecha inicial con `/app/bin/run-sat-reconciliation --date AAAA-MM-DD` y después invocar el comando ordinario. La selección usa el estado local disponible y el SAT responde con el estado actual. Una fecha recuperada no reconstruye lo que el SAT habría respondido en el pasado.

```sql
SELECT r.business_date, c.title, d.recipient, d.delivery_started_at, d.delivered_at, d.message_id, d.provider_id
FROM sat_branch_deliveries d JOIN companies c ON c.id = d.company_id
JOIN sat_reconciliation_reports r ON r.id = d.report_id
ORDER BY r.business_date DESC, c.id;

SELECT r.business_date, i.invoice_id, i.cfdi_key, i.details->>'error' AS error
FROM sat_reconciliation_items i JOIN sat_reconciliation_reports r ON r.id=i.report_id
WHERE i.details->>'error' IS NOT NULL ORDER BY r.business_date DESC;

SELECT id, attempts, run_at, failed_at FROM delayed_jobs
WHERE handler LIKE '--- !ruby/object:SatCancellationReportDelivery%' ORDER BY id DESC;
```

Cada entrega guarda el destinatario utilizado y el acuse de Mailgun. El día queda marcado como entregado cuando Mailgun ha aceptado todas sus entregas. Para confirmar recepción, revisar los eventos de Mailgun por destinatario y Message-ID. Ante un rechazo explícito reintentable, Delayed Job reintenta sólo esa sucursal. Para recuperar un trabajo agotado tras corregir el correo o la configuración:

```ruby
report = SatReconciliationReport.find_by!(business_date: Date.iso8601('2026-12-18'))
delivery = report.branch_deliveries.find_by!(company_id: 3)
Delayed::Job.enqueue(SatCancellationReportDelivery.new(report.id, delivery.company_id), priority: 21)
```

Si la entrega tiene `delivery_started_at` y carece de `delivered_at`, contrastar el `message_id` guardado con Mailgun antes de reintentar. Si Mailgun aceptó el mensaje, registrar su acuse y cerrar el día cuando todas sus entregas hayan sido aceptadas. Si se confirma que no lo aceptó, limpiar sólo `delivery_started_at` de esa entrega y reencolarla. Para un envío global anterior a la migración, revisar el identificador anterior con formato `<sat-cancelaciones-AAAA-MM-DD@dominio>` antes de distribuir por sucursal.

## Pruebas

Preparar una base PostgreSQL local desechable con nombre terminado en `_test`, cargar el esquema de IDOneApi y exportar `SAT_TEST_CONNECTION` en formato Npgsql para esa base. Las pruebas de integración crean tablas temporales y simulan el transporte SAT.

```sh
dotnet test Billing/SatReconciliation.Tests
```

Para probar el contador y los filtros del modal de extremo a extremo, desde la raíz del sincronizador ejecute lo siguiente con PostgreSQL local, .NET 10 y el entorno Ruby de IDOneApi:

```sh
Billing/tests/follow-up/run.sh /ruta/a/IDOneApi nombre_de_base_local_con_esquema_migrado
```

La prueba copia solo el esquema a una base temporal, carga dos sucursales sintéticas y lee el endpoint autenticado antes y después de tres conciliaciones con respuestas SAT simuladas. Verifica el contador, las filas de cada pestaña, un folio con dos UUID y la separación por empresa. Al terminar elimina la base temporal. Si se define `FOLLOWUP_SNAPSHOT_DIR`, guarda en ese directorio existente los JSON sintéticos para probar la interfaz con las mismas respuestas.

En IDOneApi con `RAILS_ENV=test` y `DATABASE_URL` hacia la base de pruebas:

```sh
bundle exec rspec spec/jobs/sat_cancellation_report_delivery_spec.rb \
  spec/requests/v1/company/refresh_cancellations_spec.rb spec/models/sales/advance_reuse_spec.rb
```

El [ejemplo sintético](ejemplo-informe.txt) muestra el contenido del correo.
