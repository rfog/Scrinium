# Manual de Scrinium para Mac

Scrinium es un gestor de documentos en el que **tus ficheros siguen siendo ficheros normales** en tus carpetas. Lo que añade es una forma rápida de **recibir, buscar, archivar y trabajar** con ellos. Este manual explica lo que hace la versión de Mac, sin tecnicismos. Si te pierdes, empieza por «Un día normal» y luego busca lo que necesites en el índice.

> Versión descrita: **0.15.2** de Scrinium para Mac (las funciones de Anaquel para Mac 0.2.9 y las que se han añadido desde entonces: trabajos en segundo plano, DEVONthink por el núcleo común…). La parte web ya no está en la aplicación: la sirve Scrinium Server (sección 14).

## Índice
1. [Conceptos básicos](#1-conceptos-básicos)
2. [La ventana principal](#2-la-ventana-principal)
3. [Un día normal](#3-un-día-normal)
4. [Buscar](#4-buscar)
5. [Archivar y organizar](#5-archivar-y-organizar)
6. [Trabajar con PDF](#6-trabajar-con-pdf)
7. [Crear documentos a partir de otros](#7-crear-documentos-a-partir-de-otros)
8. [Preguntar a tus documentos (IA)](#8-preguntar-a-tus-documentos-ia)
9. [Feeds (lector de noticias)](#9-feeds-lector-de-noticias)
10. [Capturar cosas rápido](#10-capturar-cosas-rápido)
11. [Audio](#11-audio)
12. [Reglas automáticas](#12-reglas-automáticas)
13. [Mantenimiento](#13-mantenimiento)
14. [Usarlo desde el móvil](#14-usarlo-desde-el-móvil)
15. [DEVONthink](#15-devonthink)
16. [Configuración](#16-configuración)
17. [Atajos de teclado](#17-atajos-de-teclado)
18. [Si algo falla](#18-si-algo-falla)

---


**Requisitos**: macOS 15 (Sequoia) o posterior. Hay dos aplicaciones: `Scrinium.app` para Mac con Apple Silicon y `Scrinium_x86.app` para Mac con Intel (en Intel la transcripción de audio es más lenta, porque no puede usar la tarjeta gráfica). El OCR, guardar el portapapeles y detectar ficheros que solo están en la nube necesitan las herramientas de línea de órdenes de Xcode; si faltan, macOS ofrece instalarlas la primera vez.
## 1. Conceptos básicos

- **Base**: una carpeta de tu disco que le dices a Scrinium que gestione (por ejemplo «Documentos» o «Libros»). No se copia ni se mueve nada: Scrinium la muestra tal cual. Puedes tener todas las que quieras (Archivo ▸ Añadir carpeta…, ⌘O). Al añadirla, Scrinium te pregunta el **nombre** con que se verá (de serie, el de la carpeta) y si es **solo de este Mac**. Después, con el botón derecho sobre la base en el árbol: **Cambiar nombre…** (solo cambia cómo se ve en Scrinium; la carpeta y su índice no se tocan; vacío vuelve al nombre de la carpeta) y **Solo en este Mac** / **Compartir con los demás equipos** (una base de este Mac no la ven los demás equipos que comparten la configuración). Al pasar el ratón por una base se ve su carpeta y si es solo de este Mac.
- **Inbox** (bandeja de entrada): una carpeta especial donde cae todo lo nuevo —capturas, PDF de feeds, resúmenes, transcripciones, lo que recibas desde el móvil…— para que lo revises y lo **archives** después en su sitio. Está dentro de la carpeta de datos de Scrinium y se puede cambiar en Ajustes.
- **Índice**: una «guía» de cada base que permite buscar por el **contenido** de los documentos, no solo por el nombre. Se crea y se actualiza **a propósito** (Herramientas ▸ Administrar índices… o Actualizar todos los índices); Scrinium no indexa por su cuenta mientras navegas.
- **Documento derivado**: el que sale de otro (un resumen, una traducción, un PDF con OCR…). Scrinium recuerda de cuál viene y te lo enseña (ver «Documentos relacionados»).

## 2. La ventana principal

La versión del programa aparece en el título de la ventana. Los menús están en la barra de menús del Mac (Archivo, Edición, Feeds, Herramientas, Vista, Ventana).

- **Árbol** (izquierda): Inbox, **DEVONthink** (si lo tienes, ver 15), **Favoritos**, **Búsquedas** guardadas, Feeds y una rama por cada base.
- **Lista de ficheros**: la carpeta que estás viendo, con columnas de nombre, fecha, tipo y tamaño. Pulsa una cabecera para ordenar y arrastra la línea entre dos cabeceras para cambiar el ancho de una columna; los anchos, como el reparto entre carpetas, lista y vista previa, se recuerdan.
- **Iconos**: los dos botones de abajo a la derecha de la lista, junto al número de elementos y la ruta (o Ver ▸ «Ficheros como lista» / «Ficheros como iconos»), cambian entre columnas e iconos; se recuerda. Cada tipo de fichero tiene su icono y su color, los mismos que en Windows (PDF en rojo, Word en azul, hojas de cálculo en verde, Markdown en añil con la marca «M↓», texto sin formato en gris con renglones, imágenes, audio, vídeo, libros, comprimidos, código…; las carpetas en amarillo). En iconos, los PDF muestran su primera página, los ePub su portada, las **imágenes** (también HEIC y TIFF, giradas como las hizo la cámara) una versión reducida, los documentos de **OpenDocument** y de **Office** guardados con vista previa su primera página, y los **cómics** (.cbz) su primera página; en la lista de columnas sale la misma miniatura, diminuta, en lugar del icono. El icono y la miniatura ocupan la misma caja, así que los nombres quedan alineados. Al guardar un PDF desde Scrinium (anotarlo, reorganizar sus páginas) su miniatura se rehace al momento; lo que cambie fuera de Scrinium se pone al día en la siguiente actualización del índice. Las miniaturas se guardan junto a los índices y se ponen al día al actualizar cada índice; las que faltan se hacen al verlas, de una en una. Un fichero que solo está en iCloud o en la nube no se baja para esto: conserva su icono hasta que esté en el Mac. Se desactivan en Ajustes ▸ Generales («Miniaturas de PDF y ePub en la vista de iconos»), y en Índices… están «Completar miniaturas» y «Rehacer miniaturas».
- **Vista previa**: el documento seleccionado (PDF, imagen, texto, **Markdown con formato**, **ePub con su formato**, páginas web guardadas, Office…). En un Markdown con dos o más títulos y en un ePub, el botón **Contenido** de la barra del título (que no se mueve al bajar) despliega la lista de títulos o capítulos para saltar a uno; se cierra al elegir, con Esc o pulsando fuera. Las **notas Markdown del Inbox se reabren donde dejaste de leer**, como los PDF, también en tus otros equipos si usas la configuración compartida.
- **Barra superior**: el **buscador** con su alcance, la ayuda de la sintaxis y la estrella para guardar la búsqueda, y los botones de documento (mover, copiar, OCR, PDF con texto, organizar páginas…).

Debajo de la vista previa aparece **Documentos parecidos** (ver 4). Vista ▸ Alternar disposición pone la vista previa debajo de la lista, útil en pantallas estrechas.

## 3. Un día normal

1. Lo que va llegando (capturas, notas, envíos desde el móvil) cae en el **Inbox**.
2. Abres el Inbox (⌘⇧I), miras el primero en la vista previa y pulsas **⌘⇧M** (mover). Scrinium te propone las carpetas donde hay documentos parecidos; eliges con Intro.
3. Se selecciona solo el siguiente. Repites hasta vaciar el Inbox.
4. Si te equivocas: **⌘⇧Z** deshace.
5. Cuando quieres encontrar algo, escribes en el buscador de arriba (⌘F).

## 4. Buscar

- **Buscador principal** (⌘F): escribe palabras; deben aparecer todas (sin importar acentos ni mayúsculas). Elige dónde buscar: *todas las bases*, *solo esta base*, *solo esta carpeta* o *solo lo seleccionado*. El botón de interrogación explica la sintaxis (frases entre comillas, `OR`, `-excluir`, `zor*`, `ext:pdf`…). Esc vuelve a la carpeta.
- **Resultados**: con fragmentos resaltados. La vista previa se abre ya en la primera coincidencia, marcada, y **F3** / **Mayús+F3** (o Anterior / Siguiente) recorren las demás.
- **Buscar dentro del documento**: cuando ves un texto, un Markdown, una página web, un ePub, un documento de Office o el texto de un resultado, el botón **Buscar** de la vista previa (o ⌘F con el foco en ella) despliega un cajetín. Marca todas las coincidencias (sin mayúsculas ni acentos), dice «2 de 4», e Intro / ⌘G pasan a la siguiente (Mayús+Intro / ⇧⌘G, a la anterior). Pulsar otra vez **Buscar** lo recoge y quita las marcas. Sigue abierto al cambiar de documento y busca lo mismo en el nuevo. También funciona mientras **editas** un texto del Inbox. Los PDF tienen su propio buscador.
- **Buscar solo en lo seleccionado**: selecciona varios ficheros o carpetas (⌘ o Mayús) y elige «Solo lo seleccionado»: solo se mira dentro de ellos (una carpeta cuenta con todo lo que contiene). Tienen que estar en la misma base. Con resultados a la vista, «seleccionado» son los resultados que marques.
- **Búsquedas guardadas**: la estrella junto al buscador guarda la consulta; aparece bajo «Búsquedas» en el árbol y se vuelve a ejecutar al pulsarla.
- **Buscar por nombre** (**⌘⇧F**): solo por el nombre o la ruta, muy rápido, incluso en ficheros que están solo en la nube. **Abrir** abre el fichero elegido y **Mostrar en Finder** lo enseña en su carpeta.
- **Inbox en la nube**: si el Inbox está en una carpeta de un proveedor de nube (iCloud, Google Drive, Dropbox, Synology Drive…, en su sitio habitual), el botón derecho sobre **Inbox local** en el árbol trae **Opciones del índice…**, la misma pantalla que las bases. Con «Leer archivos de nube y permitir que el proveedor los descargue al indexar», Scrinium puede abrir y procesar (también en Audio) lo que está en el Inbox y todavía no se ha descargado. Es solo de este Mac.
- **Documentos parecidos**: bajo la vista previa hay una tira plegable «Documentos parecidos» con hasta 8 documentos de tus bases que se parecen al que estás viendo. Doble clic para ir a uno. Necesita los índices al día.

## 5. Archivar y organizar

- **Mover / Copiar / Ir a** (⌘⇧M / ⌘⇧C / ⌘⇧G): abren un selector de carpetas con **favoritas**, **recientes** y **sugerencias por parecido**. También puedes arrastrar y soltar, incluso desde y hacia Finder.
- **Favoritos**: Vista ▸ Marcar carpeta como favorita (o el botón derecho sobre una carpeta) la ancla en el árbol.
- **Deshacer** (⌘⇧Z): las últimas operaciones de mover y copiar.
- **Tras borrar o mover**: al mandar algo a la Papelera o moverlo fuera de la carpeta, queda seleccionado el siguiente (o el anterior, si era el último) con el foco del teclado, así que puedes seguir con las flechas sin volver a pulsar con el ratón.
- **Menú del botón derecho**: abrir, mostrar en Finder, cortar/copiar/pegar, cambiar nombre (la extensión queda sin seleccionar, para que no la pierdas al escribir), mover a la Papelera, **Nuevo ▸ Carpeta / documento de texto / Markdown / HTML**, y las acciones de documento.
- **Poner como nombre** (Ctrl+Alt+I): selecciona un texto en la vista previa (el título de un PDF, por ejemplo) y se usa como nombre del fichero, conservando la extensión.
- **Editar textos**: los `.txt`, `.md`, el código de los `.html` y similares del Inbox (hasta 5 MB) se editan en la propia vista previa. Encima sale la barra **Lectura / Edición**: «Edición» (o el botón del lápiz) pasa a editar, **Guardar** (⌘S) guarda, **Descartar** vuelve al texto guardado y «● sin guardar» avisa de que hay cambios. El fichero conserva su codificación y sus saltos de línea. Si otro programa lo cambió mientras lo editabas, Scrinium pregunta antes de reemplazarlo. Si cambias de fichero o vuelves a «Lectura» con cambios, pregunta si guardarlos; si la app se cierra con cambios sin guardar, el texto queda en la carpeta `recovery` de los datos de Scrinium. Los `.rtf` se siguen editando en TextEdit.
- **Enlaces a documentos** (botón derecho ▸ «Copiar enlace al documento»): da un enlace `scrinium://doc/…` que puedes pegar en una nota Markdown (hay una versión ya escrita como enlace Markdown). Al pulsarlo en la vista previa de la nota —o desde cualquier otro programa del Mac— Scrinium abre el documento: lo muestra en su carpeta o, si es un PDF y el enlace lleva página, lo abre en esa página. El enlace **sigue al documento** aunque lo muevas o le cambies el nombre; si se borra, avisa de que ya no está. Los enlaces son los mismos que en Windows.
- **Documentos relacionados** (botón derecho): si un fichero viene de otro (o tiene derivados), puedes saltar al original o a sus derivados. Sigue funcionando aunque muevas o renombres. Si borras el original desde Scrinium, su resumen se queda sin el enlace a él, que ya no llevaría a nada (aunque lo recuperes de la Papelera); la dirección de la página original se conserva.

## 6. Trabajar con PDF

- **Anotar PDF** (Herramientas ▸ Anotar PDF…): abre el PDF con resaltador, subrayado, tachado, notas y búsqueda. Las anotaciones se **guardan en el propio PDF**, así que se ven en cualquier otro programa (Vista Previa, Acrobat, Scrinium para Windows). **Resaltar es igual que subrayar o tachar: selecciona el texto y pulsa uno de los puntos de color de la barra; no hace falta abrir la herramienta de resaltado.** El botón de los **colores de la página** (un círculo, a la derecha de la barra del visor) va cambiando entre **como el dispositivo** (páginas oscuras en modo oscuro), **oscuro** (fondo negro y letra gris; las imágenes se quedan como son), **invertido** (lo invierte todo, para los escaneados, que son una imagen y en oscuro seguirían blancos) y **claro**. Se recuerda en cada dispositivo. Si tienes anotaciones sin guardar, pregunta antes de cambiar.
- **Recuerda por dónde ibas**: los PDF del Inbox se reabren en la página donde los dejaste, también en tus otros equipos si compartís configuración.
- **Organizar páginas** (botón de la barra o botón derecho ▸ «Organizar páginas PDF…»): muestra las miniaturas. Puedes:
  - girar páginas (izquierda, derecha, 180°),
  - **extraer** las seleccionadas a un PDF nuevo en el Inbox,
  - **reordenar**: arrastra las miniaturas a su nuevo sitio (se coloca antes o después de la página sobre la que sueltas, según la mitad) o usa los botones de mover. Puedes arrastrar varias a la vez. También puedes **quitar** páginas y **guardar el nuevo orden** como `Nombre (reordenado).pdf`. El original nunca se modifica. Si cierras con el orden sin guardar, te pregunta.
- **Unir PDF**: selecciona dos o más PDF, botón derecho ▸ **Unir los PDF seleccionados…**. Ordénalos, ponle nombre y se crea el PDF unido en el Inbox. Las anotaciones se conservan.
- **Anotaciones del PDF** (botón derecho ▸ «Anotaciones del PDF»): extrae las anotaciones a un Markdown (con el texto que cada resaltado cubre) o las páginas con anotaciones a un PDF.
- **Todas las anotaciones** (Herramientas ▸ Anotaciones de los PDF…): una lista con las anotaciones de **todos los PDF** de la carpeta abierta, del Inbox, de **las bases que elijas** o de todas. Filtra por clase, escribe para buscar dentro del texto, doble clic para abrir el PDF **en esa página**, y exportar guarda lo que ves como un Markdown en el Inbox, con un enlace a cada PDF y a cada página. Casilla **«Solo las nuevas»**: deja a la vista solo las anotaciones aparecidas desde la última exportación; al exportar todo lo nuevo (sin filtros y con la lectura terminada) quedan marcadas como vistas. La primera lectura de una biblioteca grande tarda; se puede parar y continuar, y después solo se leen los PDF nuevos o cambiados.
- **PDF firmados o protegidos**: Scrinium no los modifica; te ofrece trabajar sobre una copia o te pide la contraseña. Los PDF con la información interna estropeada se reconstruyen al girar o anotar, sin perder páginas. Un PDF cuyo título interno no es texto (pasa en algunos ficheros) ya se puede girar, subrayar y pasar por OCR a PDF.

## 7. Crear documentos a partir de otros

Todos dejan el resultado en el **Inbox** y lo enlazan con el original:

- **Fórmulas**: las ecuaciones que un blog escribe en LaTeX para MathJax (`\( … \)`, `\[ … \]`, `$$ … $$`) se ven formateadas en el artículo, en su PDF y en los resúmenes. La que Scrinium no sepa leer se queda como estaba escrita.
- **Resumir** (Herramientas ▸ Resumir…): resumen con IA, editable, guardado como `… - resumen.md`. Al final lleva en **Documento** un enlace `scrinium://` al original: púlsalo y lo abre, aunque lo hayas movido o renombrado. Si el fichero salió de una página web (un PDF o un HTML guardado desde un feed, una captura en Markdown), lleva además en **URL** la dirección de esa página. El texto de la ventana se ajusta al ancho, con márgenes para leerlo cómodamente.
- **Crear PDF** (Herramientas ▸ Crear PDF de la selección…): convierte un documento (texto, HTML, imagen…) en PDF. Un **Markdown** sale con su formato, como el PDF de un artículo de feed: títulos, negritas, listas, tablas, fórmulas e **imágenes** (las de internet se descargan; las que estén junto al fichero también salen). Un **HTML** (por ejemplo, un artículo guardado con la estrella de los feeds) se ve y se imprime con sus imágenes de la web; en la vista previa siguen al ajuste «Cargar imágenes externas» de los feeds. Sus scripts nunca se ejecutan. Si la nota es una captura o una traducción de un artículo, la cabecera lleva su fuente, autor, fecha y la dirección original.
- **OCR** (Reconocer texto): lee el texto de una imagen o un escaneado con el reconocimiento de texto del propio Mac (Vision); no hace falta instalar nada. La **primera vez** de todas, y la primera después de actualizar Scrinium, tarda alrededor de un minuto en empezar: el Mac prepara el modelo de lectura. Después, un par de segundos por página.
- **Idiomas del OCR** (Herramientas ▸ Ajustes ▸ OCR Vision…): español, inglés, francés, alemán, italiano, portugués y neerlandés. Puedes tener **hasta tres activos a la vez**: para cada documento Scrinium lee su primera página con cada uno y se queda con el que mejor encaja. Para un documento suelto en otro idioma usa el botón derecho ▸ **«OCR en un idioma concreto»**: eliges el idioma y si quieres reconocer el texto o crear el PDF buscable. Los idiomas activos se comparten con Scrinium para Windows.
- **Leer manuscrito (con IA)** (botón derecho o Herramientas): lee los PDF o imágenes escritos a mano con un modelo que ve imágenes, el que elijas para «Leer manuscritos» en los ajustes de IA. Deja en el Inbox una nota con el texto y un enlace al original, y desde entonces el original también aparece al buscar lo que pone. Si el modelo es de internet, pregunta siempre antes de enviar las páginas. Las palabras dudosas llevan [?]. La misma orden, mientras lee, lo cancela.
- **Crear PDF buscable** (OCR a PDF): crea un PDF **con texto buscable** a partir de un escaneado. Si eliges una **carpeta de páginas escaneadas**, las une en un único PDF ordenado. Las páginas escaneadas **de lado o boca abajo** salen derechas en el PDF nuevo, con el texto en su sitio. El PDF de una carpeta se guarda **por capas** (las letras por un lado, nítidas, y el papel y las fotos por otro), así que ocupa mucho menos que las imágenes; antes de crearlo eliges el **grosor del texto** y la **calidad del fondo**. Un PDF que es **solo páginas escaneadas** (también si ya pasó por otro OCR: el texto oculto que traía se **sustituye** por el nuevo, sin repetirse) se rehace con esas mismas capas (antes de empezar te pregunta también el grosor y la calidad, una sola vez aunque elijas varios PDF; salen marcados los de Herramientas ▸ Ajustes ▸ OCR Vision…), y se queda como estaba (más el texto) si así no ocupa claramente menos, si tiene contraseña o si lleva marcadores, enlaces o un formulario con campos; la ventana **Trabajos** dice el motivo junto al nombre del resultado, y el Registro también. Una imagen suelta se guarda como imagen completa.
  - **Bandas y recuadros de color:** al comprimir se conservan las bandas y los recuadros de color, las letras grandes de color y las fotos pequeñas. Antes una banda podía quedar hueca, solo con el borde.
- **Trabajos (la cola)**: el OCR, el OCR a PDF y lo que pidas en «En segundo plano» van a una **cola** y se hacen de uno en uno, así que puedes pedir otro OCR sin esperar a que acabe el anterior y seguir usando Scrinium. Las preguntas (contraseña, grosor y calidad) se hacen al pedirlo, no después. El **reloj de arena** de la barra lateral (o Herramientas ▸ Trabajos…) se colorea mientras queda algo y abre la ventana **Trabajos**: qué se está haciendo, qué espera y qué ha terminado, con **Cancelar** en cada uno. Si varios ficheros van juntos, cada uno es un trabajo. Al leer el texto de un solo fichero, su ventana para revisarlo se abre cuando le llega el turno. La cola **no se guarda**: si sales con trabajos pendientes, Scrinium te avisa antes.
- **Traducir (mismo formato)** (Herramientas ▸ Traducir la selección (mismo formato)…): traduce al español con IA y deja `Nombre_ES.ext` en el Inbox **con el mismo formato que el original**: una página web (`.html`) sigue siendo una página, con sus imágenes, enlaces y estilo; un texto (`.txt`) sigue siendo texto y un `.md` sigue siendo Markdown (títulos, listas, tablas, citas, código y direcciones de los enlaces quedan intactos). Solo se traduce el texto, no la maquetación, y al final se añade una nota con la IA y el idioma de origen. Estos tres no necesitan estar indexados. Los demás formatos (PDF, Word, ePub…) salen como `Nombre_ES.pdf`, maquetados de nuevo desde su texto indexado. Si el texto ya está en español, no hace nada. El mismo botón cancela la traducción en curso.
- **Convertir a ePub (Calibre)**: botón derecho sobre uno o varios ficheros ▸ «Convertir a ePub (Calibre)». Necesita Calibre en /Applications o ~/Applications (calibre-ebook.com); si no está, la entrada sale apagada. Sirve para lo que Calibre lee: PDF, Word (`.docx`), `.odt`, `.rtf`, `.mobi`, `.azw3`, `.fb2`, `.html`, `.txt` y Markdown, entre otros. Con un solo fichero, o con ficheros de distintos tipos, hace un ePub por cada uno en el Inbox. Con **varios del mismo tipo** pregunta si quieres **un solo ePub** (en el orden de la lista, un capítulo por fichero en el índice) o **uno por fichero**. Volver a elegir la entrada mientras trabaja lo cancela. El original no se toca.
- **Captura web** (Archivo ▸ Capturar página web…): descarga un artículo de una dirección y lo guarda como PDF y/o Markdown. La ventana se cierra sola al guardar; si falla, se queda abierta con el motivo. «Cerrar» y Esc también la cierran. Algunas webs (por ejemplo, sciencenews.org) **solo dejan entrar a navegadores** y Scrinium no puede descargarlas: te lo dice. Ábrela en el navegador y guárdala como PDF en el Inbox.

## 8. Preguntar a tus documentos (IA)

Herramientas ▸ Preguntar a tus documentos… (o a los resultados, o a la selección). Escribes una pregunta, Scrinium busca los pasajes relevantes en tus documentos y la IA responde **citando de dónde sale** cada cosa. La respuesta se puede guardar como nota. Necesita una IA configurada (ver 16); con una IA en la nube, los pasajes salen de tu equipo. **A la selección** también se puede preguntar si los ficheros no están indexados: se leen en ese momento. Un fichero que está solo en la nube necesita el permiso de lectura de las opciones del índice de su base; los que no se pueden usar, y por qué, salen en la barra de estado.

### Proyectos y el Documentalista: qué tengo sobre lo que estoy escribiendo

Un **proyecto** es una carpeta del Inbox en la que escribes sobre algo. El **Documentalista** la lee, propone de qué temas buscar y encuentra en tus bases los documentos que hablan de cada uno, también en otros idiomas. Con los que marques como útiles, escribe un **informe**.

1. **Crear el proyecto:** botón derecho en el Inbox ▸ **Nuevo proyecto…** y un nombre. Se crea en `Inbox/Proyectos` con una nota vacía para empezar. Si ya tienes una carpeta en el Inbox, botón derecho ▸ **Convertir en proyecto**: solo se le añade un fichero pequeño, `scrinium-proyecto.json`, con los ajustes. Vale lo mismo en el árbol de la izquierda que en la lista del centro (sobre la carpeta, o en un hueco vacío estando dentro de ella). Las carpetas de proyecto tienen su propio icono en el árbol.
2. **Escribir:** un esquema y unas notas bastan. Si tienes material suelto, mételo en la misma carpeta.
3. **Botón derecho ▸ Documentalista…** abre su ventana. A la izquierda eliges **dónde buscar** (todo, o solo las bases que marques) y, si quieres, unas **instrucciones** («me interesan las fechas y las cifras»).
4. **Proponer temas:** la IA lee la carpeta y propone el **asunto** (las pocas palabras que nombran aquello de lo que escribes: «jenever, genever, Schiedam») y los **temas**, cada uno con sus palabras. **Un documento solo sale si tiene alguna palabra del asunto cerca de alguna de un tema**: un libro sobre el siglo XIX no sale si no habla además de lo tuyo. Así que repasa primero el asunto: si pones una palabra muy corriente saldrá de todo, y si falta una importante no saldrá lo que la usa. Si lo dejas vacío, sale cualquier documento con una palabra de un tema. **Revisa también los temas**: cambia títulos y palabras (separadas por comas), desmarca los que no interesen, quítalos o añade los tuyos con **+**. De esas palabras depende lo que se encuentre. Si luego escribes más, **Proponer más temas** añade los nuevos sin tocar los que ya hay, y rellena el asunto solo si está vacío.
   **Si escribes sobre la relación entre dos o tres cosas** (Verne y España), usa además **Ideas**: una en cada línea, la principal primero, y en cada línea sus palabras en cualquier idioma separadas por comas («España, español, Spain, Spanish, Espagne, espagnol»). Con dos ideas o más, lo que habla **de todas a la vez**, en el mismo fragmento, sale arriba en su propio grupo, **Lo central**. Los temas quedan debajo como contexto: solo traen documentos que hablen de la primera idea y que no estén ya en «Lo central». Con ideas, el asunto solo ayuda a ordenar. La IA las propone si están vacías y tu texto trata de varias cosas; repásalas, porque de ellas depende lo principal. No pongas aspectos como «viajes» o «novelas»: eso son temas. Si ya tenías un proyecto, escribe las ideas y busca otra vez.
5. **Buscar documentos:** salen por temas, con el fragmento en el que más se habla de él y las palabras encontradas en negrita. Doble clic lo enseña en la ventana de Scrinium. **Descartar** quita un documento de este proyecto para siempre, sin borrarlo; para recuperarlo, está al final de la lista, en **Descartados**. Lo último que encontraste se guarda con el proyecto: al volver a abrir la ventana sigue ahí, con la fecha, hasta que busques otra vez.
   **Con el teclado** se va más deprisa: **S** marca el documento elegido como «Sirve», y otra vez S se lo quita; **D** (o Supr) lo descarta y pasa al siguiente; las flechas cambian de documento e Intro lo enseña en Scrinium. Está escrito debajo del fragmento.
6. **Sirve:** guarda el documento elegido como fuente del proyecto. Queda arriba, en **Sirven**, aunque otra búsqueda ya no lo traiga, y en la nota `Informes/Fuentes.md` de la carpeta del proyecto, con su enlace y el fragmento. El botón **Nota de fuentes** la abre. Puedes escribir en ella: lo que añadas no se toca. **Ya no sirve** lo quita de los dos sitios; si lo habías cambiado en la nota, allí se queda.
7. **Hacer informe:** la IA lee los documentos marcados con **Sirve** (solo esos: los has elegido tú) y escribe un informe en la carpeta `Informes` del proyecto, que se abre al terminar. Tiene un **resumen**, lo que dice cada **tema**, **lo que no está en tu borrador**, las **contradicciones** entre el borrador y las fuentes (una fecha o una cifra distinta) y los temas para los que no has marcado nada. Cada dato lleva un número que abre su fuente, y las citas entre comillas son frases copiadas del documento, no de la IA. Con la IA de tu equipo tarda alrededor de un minuto por cada fuente. **Cada informe es un fichero nuevo**, con la fecha y la hora en el nombre: si cambias el asunto, buscas otra vez o marcas más fuentes, el siguiente informe las incluye todas y los anteriores se quedan como estaban. Si lo paras a medias, no queda nada escrito. **Compruébalo en las fuentes antes de usarlo**: la IA puede equivocarse o pasar algo por alto.

- **Buscar también por el significado** (la casilla de encima de «Buscar documentos»): pregunta además a Scrinium Server, que encuentra documentos que hablan del tema **con otras palabras**, aunque no lleven ninguna del asunto. Salen mezclados con los demás, como mucho 10 más por tema, y debajo del nombre pone «por el significado». Como siempre encuentra algo, puede traer alguno que no venga al caso: descártalo. Lo calcula tu servidor; nada va a la nube.
  - **Para activarlo, una vez en cada equipo:** Ajustes ▸ **Servidor de Scrinium…**, la dirección con la que abres la web del servidor y su contraseña. **Probar** dice si funciona. El servidor tiene que ser de la versión 3.20 o posterior y permitir el Inbox desde la web.
  - El servidor solo conoce por significado las bases que elijas. El botón **Bases…**, a la derecha de la casilla (el mismo que Ajustes ▸ **Bases por significado…**), las enseña con lo que tardaría cada una: marca las que quieras y pulsa **Guardar y preparar**. El servidor las prepara solo, aunque cierres la ventana o el programa, y ahí mismo ves cómo van. Si desmarcas una, se borra lo preparado de ella; tus documentos no se tocan. Para ver los tiempos, el servidor tiene que ser de la versión 3.21 o posterior.
  - Con **Ideas**, lo encontrado por el significado también tiene que nombrarlas: todas para «Lo central», la primera para los temas. Si buscas en otras, el aviso de encima de los resultados dice cuáles se han mirado solo por palabras. Si el servidor no responde, se busca solo por palabras y lo dice.
- Por palabras se buscan **palabras enteras** y sus plurales, en el texto de los índices: lo que no esté indexado no sale. Encima de los resultados se avisa de las bases sin índice, con el índice de hace más de una semana o que no están en este equipo.
- Lo que hay en la carpeta del propio proyecto no sale en sus resultados, ni una copia de tu borrador que esté en otro sitio. Un documento repetido en varias bases sale una sola vez, y al descartarlo se descartan todas sus copias.
- Tus facturas y papeles pueden salir si el asunto es un sitio en el que vives: desmarca la base en la que los guardas.
- Todo se guarda solo, en la propia carpeta: si el Inbox está sincronizado, el proyecto se abre igual en otro equipo.
- **La IA debería ser la de tu equipo.** Se elige en Ajustes ▸ Inteligencia artificial ▸ «Documentalista (proyectos)». Si la elegida está en la nube, o la tuya no responde, pregunta antes de enviar nada. Buscar no usa la IA.
- La carpeta `Informes` de un proyecto no entra en los índices: es donde van los informes, y la IA acabaría citándose a sí misma.

## 9. Feeds (lector de noticias)

La rama **Feeds** del árbol es un lector de RSS. Si tienes Scrinium Server, **Feeds ▸ Lector del servidor** (o **Aplicaciones ▸ Lector del servidor** en la barra lateral) abre en una ventana el lector de feeds del servidor; la primera vez pregunta la dirección, por ejemplo `mi-servidor:8787`, y se cambia en **Feeds ▸ Dirección del lector…**. Hace falta que el Mac confíe en el certificado del servidor (su autoridad, `/ca.cer`, en el Llavero), y los enlaces a los originales se abren en tu navegador. Cada fuente aparece debajo; las entradas van de la más antigua a la más reciente.

- Teclas: **J** siguiente, **K** anterior, **Espacio** baja y pasa a la siguiente, **M** leída/no leída, **W** descargar el artículo completo, **F** guardar en el Inbox como HTML, **P** guardar como PDF, **S** resumir, **T** traducir, **O** abrir el original, **R** recargar, **G / Mayús+G** primera/última, **Mayús+A** marcar todo como leído.
- Al abrir un feed se muestra su primera entrada. Los artículos van sobre página blanca y las **imágenes** se cargan de serie, como en Windows. Si un artículo no quieres que las cargue, Feeds ▸ «Desactivar imágenes externas» las quita solo en ese.
- Lo que vas leyendo **se queda en la lista**, marcado como leído, hasta que cambias de feed o de carpeta o lo recargas; así la lista no salta mientras lees. «Ocultar leídas» las quita al momento.
- Lo leído se comparte entre tus equipos —Mac, Windows y Linux— si usas la configuración compartida.
- Menú Feeds ▸ **Añadir feed…**, importar y exportar OPML, y el estilo de los artículos.
- Las imágenes de los artículos se ajustan al ancho disponible sin deformarse, aunque el feed les ponga un ancho fijo (lo hacen los blogs de WordPress).

## 10. Capturar cosas rápido

- **Nota de audio** (Archivo ▸ Nota de audio…): graba mientras la ventanita está abierta (con **Pausar** y **Reanudar**) y deja en el Inbox un `.wav` y su **transcripción** (opcionalmente con resumen). La primera vez el Mac pide permiso para usar el micrófono.
- **Ctrl+Opción+Mayús+N**: guarda en el Inbox lo que tengas seleccionado o copiado en cualquier programa como nota (o la imagen copiada). El Mac puede pedir permiso de Accesibilidad y Automatización.
- **Ctrl+Opción+Mayús+P**: captura de una zona de la pantalla al Inbox.
- **Ctrl+Opción+Mayús+W**: muestra u oculta Scrinium desde cualquier sitio.
- **Carpeta monitorizada**: todo lo que caiga en la carpeta que elijas pasa solo al Inbox.

## 11. Audio

Herramientas ▸ Audio… (⌘⇧A). Procesa los audios de una carpeta: limpia el ruido, **transcribe** con Whisper (en tu equipo) y puede **resumir**. Todo va al Inbox. Herramientas ▸ Ajustes ▸ Audio: transcripción y resumen… elige el modelo y si las notas de audio se transcriben y resumen.

## 12. Reglas automáticas

Herramientas ▸ Ajustes ▸ Reglas automáticas…. Cada regla tiene **condiciones** (tipo de fichero, el nombre contiene, el texto contiene, tamaño, antigüedad…) y una **acción**:

- Mover, Copiar o Renombrar (el destino y el nombre admiten año, mes, etc.).
- **OCR a PDF, Resumir, Traducir (mismo formato) o Transcribir**: crean un documento nuevo y dejan el original donde está (son lentas y se hacen de una en una).
- **Transcribir**: pasa a texto un audio (notas de voz del iPhone en m4a, las de WhatsApp en opus u ogg, mp3, wav, el sonido de un vídeo…) con Whisper, en tu Mac, y deja `nombre.md` junto a él. Si en los ajustes de audio está activado resumir las notas, el resumen va delante. Un audio que ya tiene su transcripción no se vuelve a transcribir. Hace falta el modelo de Whisper y ffmpeg (Ajustes ▸ Audio).

Se ejecutan a mano sobre lo seleccionado (Herramientas ▸ Aplicar reglas automáticas a la selección) o **solas** cuando algo llega al Inbox. Las reglas se comparten con Scrinium para Windows. Una regla automática solo actúa en los equipos que tengan marcada **«Ejecutar en este equipo las reglas automáticas del Inbox»**, que viene desmarcada: márcala en uno solo, o cada fichero que llegue se procesará una vez por cada equipo encendido. Lo que llegue con ese equipo apagado o el programa cerrado no se procesa después: se ejecuta a mano.

**Archivar por fecha** (Herramientas ▸ Archivar selección por fecha, o el botón derecho sobre ▶ «Aplicar reglas») mueve los ficheros seleccionados, de una base o del Inbox, a `carpeta/subcarpeta/año/mes` según su fecha de creación; la carpeta se elige en Ajustes ▸ Archivo por fecha. Sin nada seleccionado no hace nada, para no vaciar el Inbox. Se puede deshacer.

## 13. Mantenimiento

- **Índices** (Herramientas ▸ Administrar índices…): crear, actualizar y reconstruir.
- **Actualización diaria de los índices** (Ajustes › Generales, junto a la carpeta de los índices: «Actualizar todos los índices cada día a las…»; desactivada de serie): a la hora que elijas, por ejemplo 03:00, hace lo mismo que «Actualizar todos los índices». Scrinium tiene que estar abierto; si a esa hora el Mac estaba apagado o dormido, la hace en cuanto puede ese mismo día, y nunca dos veces el mismo día. Solo los índices que ya existen. **Con batería no se hace**: si el Mac no está enchufado, espera y la hace ese mismo día en cuanto lo conectes a la corriente; el registro dice que se aplazó.
- **Si falta una carpeta de salida al guardar los ajustes** (la copia secundaria o la de los PDF de feeds, por ejemplo una carpeta sincronizada que se está volviendo a crear o un disco sin montar): si no la has cambiado, los demás ajustes se guardan igual y la barra de estado y el registro avisan de que no se copiará nada ahí hasta que vuelva a estar. Si eliges una carpeta nueva que no existe, no se guarda nada.
- **Aplicaciones** (el botón de la cuadrícula de la barra lateral): un menú con el lector del servidor, el traductor de ePub, CruciGramix (crucigramas del NAS), rePub (lector de ePub del NAS) y **Cambiar la dirección** de cada una. El lector, CruciGramix y rePub se abren en su propia ventana, que **recuerda dónde estaba y su tamaño** la próxima vez que la abres desde Scrinium.
- **Duplicados** (Herramientas ▸ Buscar duplicados…): encuentra copias idénticas, conserva la que elijas y manda el resto a la Papelera.
- **Casi iguales** (botón dentro de Duplicados): documentos con casi el mismo texto aunque no sean copias exactas (retocados, en otro formato, escaneados de nuevo). Eliges cuánto tienen que parecerse: 85 %, 65 % (lo normal) o 40 %. Compara el texto de los índices, así que no abre los ficheros. Siempre se queda uno de cada grupo.
- **Texto de los PDF** (Herramientas ▸ Texto de los PDF…): encuentra los PDF en los que no se puede buscar bien porque **no tienen texto** o lo tienen **mal reconocido**. Usa el texto de los índices, así que no abre ni descarga nada. Eliges los índices, pulsas **Buscar** y arriba escoges qué ver: sin texto, texto dudoso, los que solo lee Scrinium por su OCR, o los de letras repetidas. Las fórmulas, las tablas y los anuncios también salen como dudosos aunque estén bien.
  - **Comprobar** lee de nuevo cinco páginas y enseña la página, el texto que tiene el PDF y el nuestro, y dice cuál es mejor. Si el PDF está solo en la nube, pregunta antes de descargarlo.
  - **Aceptar** quita de la lista los que están bien así, mientras no cambien. **Leer de nuevo** vuelve a guardar el texto en el índice sin tocar el PDF; es lo que hay que hacer con los de letras repetidas.
  - **Reemplazar…** cambia el PDF por una copia igual, pero con nuestro texto en las páginas en las que es mejor. Antes comprueba que se ve igual y que no le falta nada; si algo no cuadra, lo deja como estaba y dice por qué. No toca los firmados, los protegidos ni los que tienen letras de verdad en vez de un OCR. Se conservan las etiquetas de Finder.
  - **Reemplazados (originales guardados)**: cada original se guarda entero. Puedes abrirlo, compararlo con el actual, **recuperarlo** (el que había va a la Papelera) o **eliminarlo definitivamente**. No se borra ninguno solo, y la ventana dice cuánto ocupan.
- **Verificar cambios**: avisa de ficheros nuevos, borrados o cambiados respecto a la última vez por otros programas. Lo que has hecho con Scrinium, en este equipo o en otro con la misma carpeta compartida, no sale en la lista: solo se dice cuántos eran.
  - **Comparar con Windows** (Ajustes ▸ Servidor de Scrinium…): pon la dirección de Scrinium Server (la misma del lector) y la contraseña de su web. Desde entonces, lo que ya has aceptado en Windows se acepta aquí solo. Lo que está igual en Windows pero sin aceptar sale una vez, con la nota «igual en Windows», y al aceptarlo queda aceptado en los dos. Si sale «No coincide con Windows», puede que aún se esté sincronizando: vuelve a verificar después. Con el servidor apagado se verifica como siempre y se avisa. El Inbox solo se compara si está dentro de una carpeta con el mismo alias en los dos equipos. Se comparan el tamaño y la fecha; un fichero con el contenido cambiado y el mismo tamaño y fecha sale siempre.
- **Carpetas emparejadas** (Herramientas ▸ Carpetas emparejadas…, y también en la lista de Ajustes): dos carpetas de este equipo que se mantienen con los mismos ficheros. Pueden ser bases, carpetas dentro de una base o carpetas cualesquiera (un disco externo, una carpeta de red). Lo que creas, cambias o borras en una aparece en la otra unos segundos después, mientras Scrinium esté abierto; además se revisan todas cada 15 minutos (se puede cambiar, o poner 0), por si algún cambio se escapa.
  - Al añadir una pareja eliges las dos carpetas, un nombre si quieres y el sentido: **en los dos sentidos**, o **solo de A a B**, en el que B es una copia de A: lo que cambia en A pasa a B y lo borrado en A se quita de B, pero lo que solo está en B se queda allí y nunca pasa a A. Una pareja se puede dejar **en pausa** sin quitarla.
  - La **primera vez** junta las dos carpetas sin borrar nada. **Ver qué haría** enseña la lista de lo que se copiaría o borraría, sin tocar nada.
  - Lo borrado va a la **Papelera**, nunca se borra del todo.
  - Si un fichero cambió en las dos carpetas, gana el más reciente y el otro se guarda al lado, en las dos, como «nombre (conflicto fecha hora).ext». Nada se pierde.
  - Si de golpe hubiera que borrar muchos ficheros (más de 25, o del número que pongas en «Pedir sincronizar a mano si una pasada borraría más de», que es solo de este Mac; o más de la mitad), o una carpeta aparece vacía cuando antes tenía ficheros, **no se hace nada** y se avisa: puede ser un disco que no está bien conectado. Al pulsar «Sincronizar ahora» te enseña la lista y te pregunta. Si una carpeta no está (disco desconectado), la pareja espera a que vuelva.
  - No se copian ficheros ocultos (`.DS_Store`, `._…`), temporales, enlaces, paquetes de Mac (apps, bases de DEVONthink…), ni los que están solo en la nube (no se descargan); un fichero que se está escribiendo espera a la siguiente pasada. Una carpeta solo puede estar en una pareja, y las dos de una pareja no pueden estar una dentro de la otra.
  - Las parejas son de cada equipo (no se comparten con los demás). Todo lo que hace queda en el registro, y si la carpeta está en una base su índice se actualiza.
  - Está pensado para pocas carpetas y pocos cambios: en cada pasada se recorren las dos carpetas enteras.
- **Limpiar datos huérfanos** (Herramientas): quita apuntes de posiciones de lectura y relaciones de ficheros que ya no existen. No toca nada de carpetas que no estén disponibles en este Mac.
- **Registro** (Herramientas ▸ Ver registro…): qué ha hecho Scrinium y los errores.

## 14. Usarlo desde el móvil

La aplicación de Mac **no sirve la página web** (ni tiene ninguna pestaña de «Acceso web»): la sirve **Scrinium Server**, un programa aparte pensado para un ordenador que está siempre encendido. Desde el móvil o la tableta se abre su dirección (`https://…:8787`, por la VPN fuera de casa) y se instala como app en la pantalla de inicio.

La página sirve para buscar y leer los documentos, abrir y **anotar PDF**, ordenar el Inbox, enviar notas rápidas, de voz y a mano y ficheros, preguntar a tus documentos, leer los feeds (resumir y traducir un artículo), lanzar trabajos en segundo plano (resumir, traducir, OCR, transcribir, ePub, capturar una página) con su progreso, y recuerda lo último que viste cuando no hay conexión. Todo está explicado en `docs/SERVIDOR.md`.

En el Mac no hay nada que configurar para eso. Tu Mac sí puede ser el **servidor de IA** (LM Studio) al que recurren el servidor y las demás aplicaciones, y puede ejecutar el servidor si quisieras (`scrinium-server`, la misma orden que en cualquier sistema), pero lo normal es que viva en el ordenador que siempre está encendido.

## 15. DEVONthink

Si tienes DEVONthink, el árbol muestra una rama **DEVONthink** justo debajo del Inbox local, con tus bases de datos y, al desplegarlas, sus grupos. Scrinium habla con DEVONthink como DeskPanel: por su servidor MCP y **solo para leer**.

- Al elegir una base o un grupo, la lista muestra lo que contiene: grupos (también los inteligentes) y documentos, con su tipo y fecha. **Doble clic** en un grupo entra en él; en un documento, lo abre en DEVONthink.
- Al seleccionar un documento, la **vista previa** lo muestra como cualquier otro fichero (PDF, texto, Markdown, imágenes…), sin modificarlo.
- Con una rama de DEVONthink seleccionada, el **buscador** de arriba busca en DEVONthink, dentro de esa base o grupo (en todas si está seleccionada la rama entera), con la sintaxis de búsqueda de DEVONthink. Cada resultado dice en qué base y grupo está. Borrar la búsqueda vuelve al contenido.
- Botón derecho sobre un registro: abrir en DEVONthink, entrar en el grupo o copiar su enlace `x-devonthink-item://…`.
- Las acciones de Scrinium sobre ficheros (mover, cambiar nombre, OCR, reglas…) no se aplican a lo que viene de DEVONthink: allí manda DEVONthink.
- Si DEVONthink no está abierto, Scrinium pregunta antes de abrirlo.

**Ajustes ▸ DEVONthink…** (engranaje o Herramientas ▸ Ajustes): mostrar u ocultar la rama, la conexión —**HTTP**, con el puerto y el token del servidor MCP de DEVONthink (el token se guarda en el Llavero), o **Proceso local**, que arranca el ayudante MCP de DEVONthink y no necesita token—, el máximo de resultados al buscar y qué bases de datos aparecen en el árbol («Probar y leer bases» comprueba la conexión y las lista). El servidor MCP se activa en los ajustes de DEVONthink.

## 16. Configuración

Todos los ajustes están en el **engranaje de la barra lateral** y en **Herramientas ▸ Ajustes**: Generales (Inbox, carpetas, sincronización, atajos, inicio de sesión), Inteligencia artificial, Audio, OCR Vision, DEVONthink, Apariencia, Estilo de los Markdown y de los artículos de feeds, Anotaciones PDF, Límites de extracción, Reglas y Archivo por fecha. ⌘, abre los Generales.

**Acerca de Scrinium** (menú Scrinium): la versión, los créditos (con un poco de humor), lo que hace el programa cuando nadie mira y la carpeta donde este Mac guarda sus datos. Pulsa el título varias veces.

**Configuración compartida**: con una carpeta sincronizada común, Scrinium para Mac y para Windows comparten bases (con alias de rutas), favoritos, búsquedas, feeds, reglas, OCR, posiciones de lectura y relaciones entre documentos. Cada equipo publica solo lo que ha cambiado él, así que un equipo no borra lo que otro acaba de poner.

La **IA** puede ser local (LM Studio) o en la nube. Las claves se guardan en el llavero del Mac.

Con LM Studio, Scrinium usa de serie su API propia (casilla «LM Studio: usar su API propia» en Ajustes ▸ Inteligencia artificial). Así puede decirle al modelo cuánto «pensar» en cada tarea, y avisa con un error si una respuesta se corta por larga en vez de darla a medias. Algunos modelos traen ya sus ajustes:

- **Gemma 4**: no piensa al resumir ni al traducir (va mucho más rápido) y sí al preguntar a tus documentos. Usa siempre temperatura 1,0, porque con una más baja se queda repitiendo frases.
- **gpt-oss**: piensa con nivel «medio». Con «bajo», los resúmenes salían con fechas mal o datos al revés.

Si un modelo no admite el ajuste, verás el error de LM Studio en vez de un resultado. Desmarca la casilla solo si tu servidor no es LM Studio (por ejemplo, Ollama).

En la pestaña **Modelos** puedes poner un modelo distinto para resumir, traducir o preguntar: el desplegable de cada tarea ofrece los modelos de LM Studio, los elegidos para Gemini y Claude y los añadidos a mano (o puedes escribirlo como `Proveedor|modelo`). «Actualizar modelos de LM Studio» vuelve a pedir la lista al servidor; «Predeterminado» deja la tarea con el modelo de siempre.

Si el modelo elegido para una tarea (resumir, traducir o preguntar) falla, Scrinium **pregunta antes** de mandar el texto al modelo predeterminado, que puede ser de pago. Pregunta una vez por tarea; si respondes que no, la tarea termina con el error. Se desactiva en Ajustes ▸ Inteligencia artificial ▸ Modelos. Al traducir, la IA conserva tal cual las llamadas de nota, las cifras, las fechas y las referencias entre corchetes o paréntesis, y no se inventa el título en español de una obra si no está segura de él.

**Estilo de los Markdown**: la vista previa de los `.md` usa un CSS que puedes editar o devolver al de serie.

## 17. Atajos de teclado

| Atajo | Qué hace |
|---|---|
| ⌘⇧M / ⌘⇧C / ⌘⇧G | Mover / Copiar / Ir a una carpeta |
| ⌘⇧Z | Deshacer |
| ⌘F | Buscar (en la vista previa: buscar en el documento) |
| ⌘G / ⇧⌘G | Siguiente / anterior coincidencia en el documento |
| F3 / Mayús+F3 | Siguiente / anterior coincidencia de un resultado |
| ⌘⇧F | Buscar por nombre |
| ⌘⇧I | Ir al Inbox |
| ⌘⇧N | Nota nueva en el Inbox |
| ⌘⇧A | Procesar audios |
| ⌘O / ⌘R | Añadir una base / actualizar el índice |
| Ctrl+Alt+I | Poner el texto seleccionado como nombre |
| Ctrl+Opción+Mayús+W | Mostrar u ocultar Scrinium |
| Ctrl+Opción+Mayús+N / Ctrl+Opción+Mayús+P | Capturar texto / pantalla |
| ⌘E | Abrir una ventana nueva del Finder desde cualquier app, como Win+E en Windows (mientras Scrinium esté abierto) |
| F1 | Abrir este manual |
| F2, F5, ⌘⌫ (o Supr), ⌫ | Renombrar, actualizar, mover a la Papelera, subir |

Mover, copiar, ir, deshacer y los atajos globales se pueden cambiar en Ajustes. **⌘E** le gana a lo que esa combinación hace en otras apps (Expulsar en el Finder, «Usar la selección para buscar» en muchas): si lo echas de menos, cámbialo en Ajustes ▸ Atajos o déjalo sin atajo. La primera vez macOS pregunta si Scrinium puede controlar el Finder: hay que permitirlo para que abra una ventana nueva (si no, solo trae el Finder al frente). La ventana se abre en tu carpeta personal. La chuleta completa está en Herramientas ▸ Atajos de teclado….

## 18. Si algo falla

- **Este manual dentro del programa**: pulsa **F1** (o Ayuda ▸ Manual de Scrinium). Tiene un buscador (⌘F; Intro salta a la siguiente coincidencia) y el índice de arriba lleva a cada apartado.
- **No encuentra un documento**: comprueba que el índice de esa base está al día.
- **Un PDF no se deja modificar**: puede estar firmado o protegido.
- **Una tecla global no responde**: otro programa puede tener ya esa combinación, o falta el permiso de Accesibilidad en Ajustes del Sistema ▸ Privacidad y seguridad.
- **La nota de audio no graba**: activa Scrinium en Ajustes del Sistema ▸ Privacidad y seguridad ▸ Micrófono.
- **Algo raro**: abre **Registro** (Herramientas ▸ Ver registro…); ahí queda cada acción y cada error.
