import { z } from 'zod'

// zod tries `new Function` to go faster. The content policy of the site refuses it and the browser reports it each time.
z.config({ jitless: true })

export { z }
