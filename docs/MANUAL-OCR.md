# Manual de Pedefinator

Convierte un escaneado, o unas fotos de páginas, en un **PDF con texto que se puede buscar y copiar**, casi siempre mucho más pequeño. El original no se toca nunca: siempre se guarda un PDF nuevo. El nombre es provisional.

> Versión descrita: **0.10.2**.

## Lo básico
1. **Abre** un PDF, varias imágenes, una carpeta de imágenes o un [fichero comprimido con ellas](#abrir-un-fichero-comprimido) (botón **Abrir**, o arrastrando a la ventana). Las imágenes van por orden de nombre y serán las páginas de un único PDF. También puedes abrirlo desde Scrinium: botón derecho en el fichero ▸ **Abrir en Pedefinator**. En el Mac, si ya tenías otro documento, se abre en la misma ventana, y lo hecho con el anterior queda guardado; si Pedefinator está ocupado, te avisa y no lo abre.
2. **Mira** cómo queda cada página. Las que están de lado o boca abajo se ponen derechas solas, y las torcidas se enderezan.
3. **Cambia** lo que no te guste, para todo el documento o para algunas páginas.
4. **Guardar PDF…**, arriba a la derecha. Al terminar, abajo dice cuánto ocupaba y cuánto ocupa, y puedes abrir el PDF o su carpeta. Si es una novela que quieres leer en un lector electrónico, [expórtala a ePub](#exportar-a-epub).

En el Mac, la **primera lectura** de todas tarda alrededor de un minuto en empezar, mientras el sistema prepara el modelo de lectura.

No hace falta nada más: las páginas que falten por leer se leen al guardar. Si prefieres revisarlas antes, prepara el documento.

Tampoco hace falta terminar de una vez: [lo que haces se guarda solo](#dejarlo-y-seguir-otro-día).

## Dejarlo y seguir otro día
Lo hecho con cada documento se guarda solo: el texto leído y corregido, los giros, los ajustes, las páginas unidas o partidas, los recortes y el índice. Al volver a abrir el mismo documento, aunque lo hayas movido o cambiado de nombre, está todo como lo dejaste, y abajo dice de cuándo es.

- **Empezar de cero…**, en los ajustes de **Documento**, grupo **Datos del PDF**, lo olvida todo. No toca el original ni los PDF que ya hayas guardado.
- Se guarda en este ordenador, dentro de la carpeta de datos del programa. Ahí está el texto de tus documentos: tenlo en cuenta si compartes el ordenador.
- Lo que lleva un año sin abrirse se borra.
- Si el documento cambia por dentro, se trata como uno nuevo.

## Abrir un fichero comprimido
Un ZIP, 7z, RAR o TAR (también CBZ, CB7 y CBR) lleno de imágenes se abre como si fuera su carpeta, sin descomprimirlo antes: de uno en uno, y será un PDF. Si dentro hay carpetas, van una detrás de otra. Lo que no son imágenes no se tiene en cuenta. Al guardar se propone la carpeta y el nombre del fichero comprimido.

Mientras está abierto, las imágenes ocupan sitio en el disco, en una carpeta temporal que se borra al cerrar. Uno con contraseña, o con nombres en letras que tu sistema no conoce, no se abre: descomprímelo y abre la carpeta.

## Preparar el documento
**Preparar**, en la barra de arriba, lee todas las páginas, detecta su giro y ve de qué tipo es cada una: **Texto**, **Mixta** (texto con imágenes), **Imagen** o **En blanco**. El tipo sale debajo de cada miniatura (sirve para [ajustar juntas las páginas parecidas](#ajustes-para-cada-tipo-de-página)), y al terminar abajo dice cuántas hay de cada uno y cuántas ha girado. Mientras trabaja puedes seguir mirando páginas. **Cancelar** lo para sin perder lo hecho, y **Seguir preparando** continúa donde se quedó. En Windows lee varias páginas a la vez, hasta ocho según el ordenador: una revista de 130 páginas puede estar en medio minuto en uno potente. En el Mac van de una en una y tarda más.

Una página en blanco no tiene letras que digan cómo va. Con **Girar también las blancas** marcada (en los ajustes de **Documento**, grupo **Colocación**), al terminar de preparar se comparan con las demás: si la mayoría están de pie y una blanca está tumbada (o al revés), se gira como las de su lado. Puedes poner y quitar la casilla también después, y se recuerda para el siguiente documento. No toca las que tengan un tamaño distinto, como el interior de unas tapas abiertas, ni las que hayas fijado a mano.

## La vista «Páginas»
Arriba eliges entre dos vistas: **Documento**, con una página grande y los ajustes, y **Páginas**, con todas a la vez para corregir su giro, [unirlas](#unir-páginas) o [partirlas](#partir-en-dos-una-doble-página). **Páginas** se activa al terminar de preparar.

Enseña todas las páginas **ya giradas**, para corregir las que no estén bien; las que son casi todo imagen son las que más se equivocan. Las que ha girado el programa llevan la marca «Girada», o «Girada por su forma» si es una blanca girada con la casilla, y si hay alguna se empieza por ellas. Arriba eliges ver **Todas**, las **Giradas por el programa** o las **Fijadas a mano**, y con **Tamaño** las amplías.

- Las dos flechas de cada página la giran a un lado o al otro.
- Una página que giras queda **fijada**, con el candado cerrado: el programa ya no la cambia aunque el giro del documento esté en «Detectar». Con el candado también fijas una que ya está bien.
- Abre el candado para que vuelva al giro detectado.
- Doble clic en una página la abre en la vista **Documento**. A ella se vuelve también con su botón o con Esc.

Una página girada a mano se vuelve a leer al guardar, o antes con **Volver a leer**.

## Unir páginas
Una lámina o una foto a doble página son dos páginas del PDF, y si la lámina está impresa de lado, al girar cada una por su cuenta se queda partida. En la vista **Páginas** puedes convertirlas en **una sola página más grande**, que se lee y se gira entera:

1. Marca la casilla de cada página, arriba a la derecha. Tienen que ir seguidas; hasta seis.
2. Pulsa **Unir en una página**. Queda en el sitio de la primera, con los números de todas («82-83»), ya leída y girada.

Con la página unida marcada puedes **Cambiar el orden** de sus partes, **Poner una debajo de otra** (o una al lado de otra) y **Separar**, que las deja como estaban. También puedes girarla con las flechas, como cualquier otra.

- Las partes se juntan tal como están, sin alinearlas: en un libro escaneado en papel puede notarse la unión, o faltar lo que se come el lomo.
- Si no son del mismo tamaño, se ajustan para que casen.
- Los marcadores y los enlaces que llevaban a cualquiera de ellas llevan a la página unida.
- El PDF nuevo tiene una página menos por cada una que unes, así que si lo lees a dos páginas, las parejas que vienen detrás pueden cambiar.

## Partir en dos una doble página
Un libro escaneado abierto sale con dos páginas en cada hoja. **Partir en dos** las separa, en orden: primero la izquierda y luego la derecha. Cada mitad se lee, se gira, se endereza y se recorta después como una página más.

- **Una página**: elígela y pulsa **Partir en dos…**, en **Colocación**, con los ajustes puestos en esa página. Una línea naranja marca el lomo; si no cae en su sitio, arrástrala o muévela con las flechas, y pulsa **Partir por aquí**.
- **Varias**: elígelas (o **Todas**) y pulsa **Partir en dos las dobles**. El programa busca el lomo de cada una y deja enteras las que no son más anchas que altas, como las cubiertas. Al terminar dice cuántas ha partido.
- También en la vista **Páginas**, marcando las páginas: ahí se ve bien si alguna no se ha partido por su sitio.

Si una hoja está tumbada, comprueba antes que está bien girada: se parte tal como se lee. Con una mitad elegida, **Juntar las dos mitades** la deja como estaba. Una mitad no se puede volver a partir.

## Título, autor e índice
Están en los ajustes de **Documento**, grupo **Datos del PDF**.

- **Título** y **Autor** son los que el PDF dirá en sus propiedades, los que enseñan muchos lectores y bibliotecas. Si el PDF ya los tiene, salen esos; si no, se toman del nombre del fichero o de la carpeta («Apellido, Nombre - Título»). Corrígelos o bórralos.
- **Índice de capítulos…** se activa al preparar el documento. Busca dónde empieza cada capítulo y te enseña la lista: quita la marca a los que sobren, corrige los títulos y los números de página, y añade los que falten. Al entrar en uno se ve su página detrás. La flecha lo mete dentro del anterior, como los capítulos de una parte. **Poner en el PDF** los guarda como marcadores.

El índice se busca por los títulos («Capítulo 3», «Prólogo»), por la letra más grande o por ir solos y centrados: en un libro normal acierta casi todos, pero en una revista, o si los capítulos empiezan sin título, habrá que corregir más. No se pone nada si no lo aceptas. Un PDF que ya tenía marcadores conserva los suyos mientras no los sustituyas.

## Revisar el texto dudoso
Al leer, el programa corrige solo algunos errores muy repetidos en los libros en español («EI» por «El», «10» por «lo», «jQue» por «¡Que») y señala las palabras que no están en el diccionario.

1. En **Ver**, encima de las miniaturas, elige **Con texto dudoso**: quedan solo las páginas que tienen algo que mirar.
2. En la vista **Texto**, las palabras dudosas llevan un recuadro naranja en la página. La que estás mirando va en rojo, y abajo se ve ampliada junto a lo que se ha leído.
3. Escribe lo que pone, o pulsa una de las sugerencias. **Intro** la corrige y pasa a la siguiente; si no la has cambiado, la da por buena, igual que **Está bien**.

**También en los otros sitios** corrige a la vez todas las que ponen lo mismo. Para corregir una palabra que no está marcada, púlsala en la página o en el texto.

Lo corregido es lo que se podrá buscar y copiar en el PDF, y lo que se leerá en el ePub; la imagen de la página no cambia. Si giras una página o se vuelve a leer, sus correcciones se pierden: déjalo para el final.

Los diccionarios son los del sistema. De un idioma que no tenga, solo se señalan las palabras con una forma imposible, como las que mezclan letras y números. Un nombre propio que salga varias veces se da por bueno, y una palabra mal leída que exista de verdad no se detecta.

## Exportar a ePub
**Exportar a ePub…**, en la flecha que hay junto a **Guardar PDF…**, hace un libro con el texto corrido, para leerlo en un lector electrónico o en el móvil con el tamaño de letra que quieras. Une los párrafos partidos entre dos páginas y las palabras cortadas a final de línea, quita los números de página y los encabezados, y pone las ilustraciones en su sitio. La primera página es la portada.

- Los capítulos son los del [índice](#título-autor-e-índice). Si no lo has preparado, se usan los que encuentra el programa: en un libro que te importe, revísalo antes.
- El título y el autor son los de los ajustes de **Documento**.
- Las páginas dejadas fuera no entran. Las que falten por leer se leen entonces.
- Los errores de lectura se notan más que en un PDF, donde se ve la página: conviene [revisar antes el texto dudoso](#revisar-el-texto-dudoso).

Está pensado para **novelas y libros de texto corrido**. Una revista, un libro con tablas o uno con mucha maquetación sale desordenado: para esos, mejor el PDF.

## Ver una página
- **Resultado**: como quedará en el PDF nuevo.
- **Original**: como está ahora.
- **Comparar**: las dos, una al lado de la otra. Con zoom se mueven juntas.
- **Texto**: la página y, al lado, lo que se ha leído en ella, para [corregirlo](#revisar-el-texto-dudoso).

Zoom con los botones o con Ctrl y +, − o 0 (en el Mac, ⌘, o pellizcando con dos dedos en el trackpad). **AvPág** y **RePág** cambian de página. Debajo se ve el idioma, si la página se comprime y cuánto menos ocupará que la original (un 85 % es que se queda en el 15 %), o por qué se queda como estaba.

## Ajustes
A la derecha eliges para quién valen: **Documento** (todas), las de un tipo, o las páginas elegidas en la lista. Elige varias con Ctrl o Mayús, con **Todas**, o escribiendo algo como `1-3, 8, 12-` y pulsando Intro. Una página con ajustes propios lleva un punto naranja, y **Quitar los ajustes propios**, al final, la devuelve a los de su tipo o a los del documento.

Van en cuatro grupos: **Colocación**, **Aspecto y tamaño**, **Texto e idiomas** y **Datos del PDF**. Pulsa el nombre de uno para abrirlo o cerrarlo; se recuerda para la próxima vez. A la derecha del nombre dice qué tiene cambiado, así que se ve sin abrirlo.

En los ajustes de un tipo o de unas páginas, lo que sale **en gris** es lo que toman del documento o de su tipo, y lo que sale **en negrita** es lo que has elegido para ellas. Para dejar uno como estaba, elige en su lista la primera opción, la que empieza por «Como».

### Ajustes para cada tipo de página
Con el documento preparado, **Ver**, encima de las miniaturas, deja en la lista solo las páginas de un tipo y dice cuántas hay. Al elegir uno, los ajustes de la derecha pasan a ser los de ese tipo, por ejemplo **Imagen (12)**: puedes dejar el fondo en calidad alta solo en ellas y compacto en las de texto. **Quitar los ajustes de este tipo** los borra.

Lo elegido para una página manda sobre lo de su tipo, y lo de su tipo sobre lo del documento.

Si una página no es del tipo que dice el programa, elígela y cambia **Tipo de página**: toma los ajustes de su nuevo tipo y, si estabas viendo solo las del anterior, sale de la lista. Con **Detectado** vuelve al que se encontró. Se puede hacer con varias a la vez.

| Ajuste | Para qué |
|---|---|
| **Giro** | Detectarlo, o girarla a mano |
| **Inclinación** | Enderezar las páginas que quedaron algo torcidas, o dejarlas como están |
| **Márgenes** | Como están, **Quitar los bordes** o **Quitar bordes e igualar** (ver debajo) |
| **Compresión** | Automática (solo si es un escaneado y ahorra espacio), comprimir siempre o dejar la original |
| **Grosor de la letra** | Fina, normal o gruesa, en las páginas comprimidas |
| **Negrura de la letra** | El color de la letra negra o gris, en las páginas comprimidas: como el original, más oscura o negra. Para una letra desvaída. No cambia la forma de los trazos ni la letra de color |
| **Papel** | Cómo queda el papel de las páginas comprimidas: como el original, **Igualar** o **Blanquear** (ver debajo) |
| **Calidad del fondo** | La del papel y las fotos, en las páginas comprimidas |
| **Motas y polvo** | Quitar o dejar los puntos sueltos del escáner |
| **Idioma** | Detectarlo, o decir cuál es |
| **Texto** | Reconocerlo, **Conservar el que tiene** (ver debajo) o no reconocerlo. Sin reconocer, la página no se podrá buscar, salvo que ya tuviera texto y se deje la original |
| **En el PDF nuevo** | Dejar fuera una página |

### Conservar el texto que ya tiene
Muchos escaneados vienen ya con el texto que les puso otro programa, como Acrobat o ABBYY. De serie, Pedefinator lo sustituye por el suyo. Si el que trae es mejor (letra de máquina, cursivas, impresión floja), elige **Conservar el que tiene** en **Texto**: la página se comprime igual, y el texto de antes queda en su sitio.

Para comparar, mira la vista **Texto** y cambia el ajuste: debajo de la página dice **con el texto que ya tenía** cuando es el de antes. Las páginas que no tengan ninguno se reconocen, y lo mismo las páginas unidas y las imágenes. Puedes elegirlo en todo el documento o solo en unas páginas. El programa no corrige solo ese texto, pero señala igual las palabras dudosas.

### El papel: igualar y blanquear
Pensado para las páginas **fotografiadas** (con el móvil o un escáner de los que hacen una foto) y para el papel amarillento o gris.

- **Igualar** quita las sombras, los cambios de tono y las tiras negras o blancas de los bordes, y deja en todas las páginas el mismo color de papel, el del documento.
- **Blanquear** hace lo mismo y además deja el papel blanco. Quita también lo que se transparenta del otro lado y las manchas suaves. El PDF suele ocupar menos.

Las fotos, los dibujos, el texto de color y las notas a lápiz se conservan, aunque un lápiz muy claro puede salir entrecortado. Un papel de color, azul o verde, se iguala pero no se blanquea. Una página que es toda foto, o una cubierta con dos colores de fondo, se queda como está. Si alguna no queda bien, elígela y ponle **Como el original**.

### Páginas torcidas y márgenes
**Enderezar** viene activado: corrige hasta 8 grados, guiándose por las líneas de texto. Una página sin líneas, como una foto, no se toca. Debajo de la página dice cuánto se ha enderezado.

En **Márgenes**, que de serie se dejan **Como están**:

- **Quitar los bordes** recorta lo que no es papel: el negro del escáner, la sombra del lomo o un trozo de la página de al lado. Si no está claro que sobre, se queda. En una foto que llena la página solo quita una tira oscura y lisa, como el borde del escáner: un cielo que se oscurece hacia arriba es parte de la foto.
- **Quitar bordes e igualar** además deja las páginas del mismo tamaño y con el texto a la misma altura, añadiendo papel donde falte. Las cubiertas, las láminas grandes y otras de tamaño muy distinto conservan el suyo.

Recortar o igualar obliga a comprimir las páginas, salvo las que tengan **Compresión** en dejar la original.

### Enderezar y recortar a mano
Con una página elegida, **Enderezar y recortar a mano…**, en **Colocación**, con los ajustes puestos en ella:

1. Mueve **Inclinación** hasta que el texto siga las líneas azules. **La detectada** vuelve a la que encontró el programa.
2. Arrastra los lados o las esquinas del marco naranja: queda lo de dentro.
3. **Aplicar**. Con varias elegidas, **Recortar igual** pone el mismo marco en todas, cada una con su propia inclinación.

**Quitar lo hecho a mano** la devuelve a lo automático, y **Cancelar** o Esc salen sin cambiar nada. Un recorte a mano manda sobre **Márgenes**: esa página se queda del tamaño que le des.

### Idiomas que se detectan
En los ajustes de **Documento**, grupo **Texto e idiomas**: hasta tres; cuantos menos, más rápido y menos confusiones. En Windows, los apagados no están instalados, y ahí mismo dice cómo añadirlos.

El grosor, la negrura, el papel, la inclinación, los márgenes, el fondo, las motas y los idiomas del documento se recuerdan para el siguiente. Lo demás es solo de ese documento, y [se guarda con él](#dejarlo-y-seguir-otro-día).

## Conviene saber
- Una página que **ya tiene su texto** (un PDF hecho con un programa) se queda como está, sin repetirlo. Si el texto era de un OCR anterior, el nuevo lo sustituye, salvo que elijas [conservarlo](#conservar-el-texto-que-ya-tiene).
- Se conservan los marcadores y los enlaces.
- La letra se comprime **sin pérdida**. El papel y las fotos pierden algo de detalle fino, como en un JPEG: si te importan las fotos, pon **Calidad del fondo** en alta, en todo el documento o solo en las páginas de tipo **Imagen**.
- Los PDF comprimidos usan JBIG2 y JPEG 2000, que forman parte del formato PDF desde hace más de veinte años. Un lector muy antiguo o muy sencillo podría no mostrarlos bien.
- Una imagen que no se puede leer se queda fuera, y se dice al guardar.
- Un PDF con **contraseña** no se abre: quítasela antes.
