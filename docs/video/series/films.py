"""The films: one for each feature. A film is (id, title, first line, scenes, last line). Every amount on screen comes from out.json, which capture.py wrote."""
def T(key,pick=None,hl=None,cmd=None,cut=None): return dict(v='term',key=key,pick=pick,hl=hl,cmd=cmd,cut=cut)      # what the program printed
def C(key,pick=None,hl=None,cmd=None): return dict(v='code',key=key,pick=pick,hl=hl,cmd=cmd)      # code
def I(img,at=(0,0,1),cmd=None): return dict(v='img',img=img,at=at,cmd=cmd)                         # a picture: left, top and width of the part to show
def B(*lines): return dict(v='big',lines=list(lines))
COST=r'^(Monthly|aws_|azurerm|google_|Deploy|Persist|Service|Orders|Web|Carts|Jobs|Total|Change )'
F=[
('estimate','What will this code cost?','What will this code cost? You can know before you create anything.',[
 ('This is the code of a small online shop. Web servers, a database, and a few other parts.',C('main.tf',r'^resource')),
 ('One command reads the folder and prints the bill, line by line.',T('estimate',COST)),
 ('The expected amount is 1,149 dollars a month. The database costs the most.',T('estimate',COST,r'^(aws_db|Total)')),
 ('It also needs no cloud account, because the prices come with the program.',T('estimate',COST,r'^Total'))],'See the bill before you apply.'),
('range','A range, not one number','A single number for a cloud bill is a guess. Forebill shows a range.',[
 ('Some costs are fixed by the code. This cache has the same low, expected and high amount.',T('estimate',COST,r'elasticache')),
 ('Others depend on traffic. The load balancer can cost 28 dollars, or 146.',T('estimate',COST,r'aws_lb\.')),
 ('So the whole project costs between 1,011 and 1,955 dollars, and you expect 1,149.',T('estimate',COST,r'^Total')),
 ('It also names the three things that move the total most, so you know which numbers to find out first.',T('estimate',r'^(What moves|  aws)'))],'Know the bill, and how sure it is.'),
('sku','Check every price','How do you know that a price is right? You can check it.',[
 ('Ask for details, and every line shows how it was calculated.',T('details',r'^aws_db_instance|postgres db|Storage, gp3|Extra backup|^aws_elasticache|redis cache')),
 ('The database runs 730 hours, at 42.4 cents an hour.',T('details',r'^aws_db_instance|postgres db|Storage, gp3|Extra backup|^aws_elasticache|redis cache',r'postgres db')),
 ('At the end is the product code of the cloud provider. Look it up in the public price list, and you find the same price.',T('details',r'^aws_db_instance|postgres db|Storage, gp3|Extra backup|^aws_elasticache|redis cache',r'postgres db')),
 ('It also says what is known from the code, and what is assumed.',T('details',r'^aws_db_instance|postgres db|Storage, gp3|Extra backup|^aws_elasticache|redis cache',r'assumed'))],'No price without a source.'),
('groups','Who or what costs the most?','A long bill is hard to read. Forebill can group it.',[
 ('The top command puts the most expensive parts first. Three of them make 80 percent of this bill.',T('top',None,r'32%|24%')),
 ('Group by service, and both gateways become one line.',T('service',r'^(service|aws)',r'nat_gateway')),
 ('Or group by a tag. Here, the parts with no environment tag cost more than the tagged ones. Somebody should fix that.',T('tag',r'^(tag|\(no|prod)',r'no tag')),
 ('You can also group by module, region or file.',B('module','service','region','file','tag'))],'Find the big costs first.'),
('diff','What does this change cost?','You change a few lines of code. What does that do to the bill?',[
 ('Here are some of the changes. More web servers, and a standby copy of the database.',C('samplediff',r'desired_capacity|max_size|multi_az')),
 ('Compare the old folder with the new one.',T('diff',r'^(Total|Change|  added|  changed)')),
 ('The change adds 580 dollars a month. The bill doubles.',T('diff',r'^(Total|Change|  added|  changed)',r'^Change')),
 ('And you see where it comes from. A new cache, the standby database, and one more server.',T('diff',r'^(Total|Change|  added|  changed)',r'elasticache|db_instance|autoscaling')),
 ('It also compares with an older version in git, or reads a Terraform plan.',B('diff old new','diff shop --since HEAD~1','diff plan.json'))],'Every change has a price.'),
('history','Which commit made it expensive?','The bill has grown for months. Which change did it?',[
 ('Forebill goes through the git history, and prices every version of the code.',T('history',r'^(commit|\w{8} )',None,None,78)),
 ('In November, bigger web servers added 252 dollars a month. That was the largest step.',T('history',r'^(commit|\w{8} )',r'Bigger',None,78)),
 ('All versions use the prices of today. So every difference comes from the code, and not from a price change.',T('history',None,r'^All',None,78))],'Every commit, with its cost.'),
('dashboard','All projects on one page','You have many projects. What do they cost together?',[
 ('One command prices every project under a folder, and writes one web page.',I('dashboard',(0,0,1),'forebill dashboard all --out dashboard.html')),
 ('Here are a shop on AWS, a project on Azure, and one on Google Cloud. Together, 2,884 dollars a month.',I('dashboard',(0,0,1),'forebill dashboard all --out dashboard.html')),
 ('It is a single file. You can send it, or put it on your own server. Nobody needs an account to read it.',B('One file','No server','No account'))],'All your projects, one page.'),
('fix','Cheaper settings, written for you','Finding a saving is one thing. Somebody still has to change the code. Forebill does that too.',[
 ('It lists every saving, with the amount and the risk.',T('fix',r'a month  ')),
 ('Safe means that everything keeps running while the change is made.',T('fix',r'a month  ',r'\[safe\]')),
 ('Add apply, and it changes the safe ones in your files. Here, two old disk types become newer and cheaper ones.',C('applydiff',r'^(@@|[-+] )',None,'forebill fix shop --apply')),
 ('Only those lines change. You read the difference, like any other change, and you decide.',C('applydiff',r'^(@@|[-+] )',r'^[-+]','forebill fix shop --apply'))],'Savings that end up in the code.'),
('checks','26 kinds of savings','Forebill looks for 26 kinds of waste. Here are some of them.',[
 ('Old machine types and old disks, when a newer one does the same work for less.',T('checks',(0,13),r'^(newer|arm|gp3|io-disk)')),
 ('Things that nothing uses. Forgotten disks, addresses and load balancers.',T('checks',(12,27),r'^unused')),
 ('Test machines that run all night, although nobody works then.',T('checks',(0,13),r'^off-hours')),
 ('And old database versions, where the provider charges extra for support.',T('checks',(8,21),r'^extended')),
 ('Each saving is calculated by pricing your code again with the change in it. It is not a rule of thumb.',T('fix',r'a month  '))],'26 checks. All of them free.'),
('fit','Reach a budget','You have 1,000 dollars a month. The code costs 1,149. What do you change?',[
 ('Give Forebill the budget. It looks for the changes with the least risk that reach it.',T('fit',r'a month')),
 ('Here it needs three. A cheaper cache, a newer machine type, and one disk that nothing uses.',T('fit',r'a month',r'a month  ')),
 ('The result is 998 dollars. The budget is met.',T('fit',r'a month',r'budget')),
 ('And when a budget cannot be reached, it says that too, and shows the lowest amount it found.',B('1,149 → 998 dollars','with three changes'))],'Start from the budget.'),
('commit','Commit without losing money','Cloud providers give a discount if you commit for one year. But a wrong commitment costs money.',[
 ('Forebill shows which commitments make sense for your code.',T('commit',r'^(resource|aws)')),
 ('For the web servers, it counts two machines and not three. Only two of them run all the time.',T('commit',r'^(resource|aws)',r'autoscaling')),
 ('It also shows when each one pays back. The database needs 8.6 months. If you may remove it sooner, do not commit.',T('commit',r'^(resource|aws)',r'db_instance')),
 ('Together, this saves 151 dollars a month, with nothing paid in advance.',B('−151 dollars a month','nothing paid in advance'))],'Commit only to what always runs.'),
('regions','The same project elsewhere','The same servers do not cost the same everywhere.',[
 ('This project runs in Frankfurt, for 1,149 dollars a month.',T('regions',r'^(region|us-|eu-)',r'now')),
 ('In Ireland it would cost 81 dollars less. In Virginia, 177 less.',T('regions',r'^(region|us-|eu-)',r'eu-west-1|us-east-1')),
 ('Price is not the only reason to choose a region. Think about the distance to your users, and where your data may be stored.',T('regions',r'^(region|us-|eu-)'))],'Compare regions with one command.'),
('try','Try another size','Would a smaller database save much? Try it, without touching the code.',[
 ('Name one setting, and the values that you want to compare.',T('try',r'^(value|now|db)')),
 ('A small general machine saves 92 dollars a month. One size up costs 310 more.',T('try',r'^(value|now|db)',r't4g|xlarge')),
 ('These are prices, not speed tests. Whether the smaller one is fast enough is for you to check.',T('try',r'^(value|now|db)')),
 ('The code stays exactly as it was.',T('try',None,r'^The code'))],'Compare first. Change later.'),
('forecast','The next twelve months','What will you pay in June? Forebill can calculate it.',[
 ('Say how fast your traffic grows. Here it is 5 percent a month.',T('forecast',r'^(month|20)')),
 ('The bill goes from 1,149 dollars in January to 1,393 in December.',T('forecast',r'^(month|20)',r'2027-(01|12)')),
 ('That makes 15,136 dollars for the year. And the monthly budget is enough for every month.',T('forecast',r'^(2027-1|\$15|The budget)',r'^(\$15|The)')),
 ('When a price rise is already known, it is part of the forecast too.',B('Growth','+ known price rises','= the next 12 bills'))],'A budget for the whole year.'),
('grow','What if traffic grows ten times?','Your product becomes popular. What happens to the bill?',[
 ('Forebill prices the same code with 2, 5, 10 and 100 times the traffic.',T('grow',r'^(traffic|x)')),
 ('Ten times the traffic does not cost ten times as much. The bill about doubles.',T('grow',r'^(traffic|x)',r'^x10 ')),
 ('With 10,000 users, each one costs about 11 cents a month. With 100,000, it is about 2 cents.',T('grow',r'^(traffic|x)',r'^x1(0)? ')),
 ('It also warns you. At five times the traffic, the web servers reach the limit in your code.',T('grow',r'^(traffic|x|At)',r'^At'))],'Know the price of success.'),
('limits','How high can the bill go?','Every team fears a surprise bill. How high can yours go?',[
 ('We expect 1,149 dollars. But this code allows much more.',T('limits',r'^(The limits|     ? ?\$)')),
 ('One function has no limit. If it filled the usual account limit all month, it alone would cost 43,800 dollars.',T('limits',r'^(The limits|     ? ?\$)',r'lambda')),
 ('That is very unlikely. But a mistake or an attack can do it, and a limit in the code prevents it.',T('limits',r'^(The limits|     ? ?\$)',r'lambda')),
 ('Forebill also lists everything without a limit, so you know where to set an alarm.',T('limits',r'^(Without|  aws)'))],'Find the open end before someone else does.'),
('calendar','Price rises you can see coming','Some price rises are announced years before. Most teams still find out from the bill.',[
 ('Cloud providers charge extra for old database versions. This code uses PostgreSQL 13.',C('cloudformation',r'Orders|Postgres|postgres|EngineVersion|DBInstanceClass|Engine:|AllocatedStorage',r'EngineVersion')),
 ('It pays 292 dollars a month extra today, only for the old version.',T('cf',r'^(Orders|Ways|    \$)',r'\$292')),
 ('And the calendar shows when it becomes worse. In 2028, the extra price doubles.',T('calendar',None,r'third year')),
 ('An upgrade takes time. Now you know when it has to be ready.',B('Upgrade before the date,','not after the bill'))],'No surprise that was announced.'),
('budget','Stop a change that costs too much','A budget in a spreadsheet stops nothing. A budget in the code does.',[
 ('Write two numbers in a file next to your code. The most for a month, and the most for one change.',C('hclbudget',None,r'monthly|increase')),
 ('This change costs 580 dollars. The limit for one change is 500.',T('budget',r'^(Total|Change|  added|  changed|Rules|  BLOCK)',r'^Change')),
 ('So Forebill blocks it, and the check in your pipeline fails. Nobody merges it by accident.',T('budget',r'^(Total|Change|  added|  changed|Rules|  BLOCK)',r'BLOCK')),
 ('Teams can have their own budgets, by tag or by module. You can also choose a warning instead of a block.',C('hclteam'))],'A limit that works before you pay.'),
('rules','Your own rules','Some decisions should not depend on who reviews the code that day.',[
 ('This rule says that machines with a graphics card need approval.',C('hclrule')),
 ('Somebody writes one into the code. The bill more than triples.',T('gpu',r'^(aws_auto|Total|Rules|  BLOCK)',r'aws_auto|Total')),
 ('Forebill stops it twice. Once for the rule, and once for the budget.',T('gpu',r'^(aws_auto|Total|Rules|  BLOCK)',r'BLOCK')),
 ('You can also require tags, allow only some regions, or turn any saving into a rule. An exception needs a reason and an end date.',C('hclmore'))],'Rules in a file. Free, for every team.'),
('comment','The cost in every pull request','The best moment to talk about cost is before the merge.',[
 ('Forebill can write this comment into the pull request. The first line says what the change adds.',I('comment',(0,0,1),'forebill comment shop-before shop')),
 ('Below it is each part that changed, with the amount before and after.',I('comment',(0,.13,1),'forebill comment shop-before shop')),
 ('Then come the ways to pay less. When you push again, the same comment is updated.',I('comment',(0,.47,1),'forebill comment shop-before shop')),
 ('It is made for GitHub, GitLab, Bitbucket and Azure DevOps. This part is new, so try it on a test project first.',B('GitHub','GitLab','Bitbucket','Azure DevOps'))],'Cost is part of the review.'),
('learn','Learn from a real bill','Every estimate has assumptions. Your last bill has the facts.',[
 ('Before, Forebill has to assume. 100 gigabytes through each gateway, for example.',T('learnbefore',COST,r'nat_gateway')),
 ('Now give it a bill. This one is an example that we made. Yours comes as a file from your cloud provider.',T('learn',r'^(usage|  data|  egress|  ingest|\}|discount|  percent)',None)),
 ('It finds the real usage. More than 600 gigabytes for each gateway, and a discount of 10 percent.',T('learn',r'^(usage|  data|  egress|  ingest|\}|discount|  percent)',r'data_gb|percent')),
 ('It also shows what you pay for that is not in this code at all.',T('learn',r'^(The bill|Paid|       \$)',r'Route')),
 ('Save the result next to your code. The next estimate uses your numbers.',B('Your bill stays','on your computer'))],'Less guessing after every bill.'),
('usage','Tell it what you know','Forebill cannot know how many visitors you have. But you can tell it.',[
 ('One command writes a file with everything it had to assume.',C('inithcl',(8,23),None,'forebill init shop')),
 ('Each line says what the number means. Low, expected and high.',C('inithcl',(8,23),r'data_gb','forebill init shop')),
 ('Change the ones you know. One number means that you are sure.',C('hclusage')),
 ('The range becomes smaller, and the estimate becomes yours.',B('Assumed','→ known'))],'Better numbers in, better numbers out.'),
('ask','Ask in plain words','You do not have to learn the commands. You can ask.',[
 ('Is Ireland cheaper? Forebill picks the right command, and shows you which one.',T('ask.a1',r'^(>|region|us|eu)',r'^>')),
 ('How do I get under 1,000 dollars a month? That is the budget command.',T('ask.a3',r'^>|a month  |This meets',r'^>|meets')),
 ('A small language model does this. It runs on your own computer, so the question and the code do not leave it.',B('The model picks the command','The price list gives the amount')),
 ('The model never says a price itself. Every amount comes from the price list.',T('ask.a2',r'^(>|value|now|db)',r'^(now|db)')),
 ('And when a question is about something else, it says so.',T('ask.a5')),
 ('The model is a separate download, and it is not public yet. Everything else works without it.',B('ask is optional'))],'Questions in, checked prices out.'),
('mcp','For AI assistants','AI assistants write a lot of infrastructure code. They do not know what it costs.',[
 ('Forebill can be a tool for them. It uses the open MCP standard, so many assistants can connect to it.',T('mcp',None,None,'claude mcp add forebill -- forebill mcp')),
 ('The assistant gets nine tools. It can price the code, compare sizes, or look up a price.',T('mcp',None,r'estimate|try_values|find_price','claude mcp add forebill -- forebill mcp')),
 ('Here it asks for the price of another database. It gets the amount from the price list, instead of remembering an old one.',T('mcpcall',None,None,'try_values  orders.instance_class = db.m7g.large')),
 ('These tools only read. They cannot change your code or your cloud.',B('Nine tools','They only read'))],'Your assistant can check the price.'),
('editor','The cost inside your editor','The cheapest moment to change your mind is while you type.',[
 ('In the editor, Forebill writes the monthly cost above each resource.',C('lens',(71,80),r'^§')),
 ('Point at a resource, and you see how the amount is made.',T('hover',None,None,'aws_db_instance.orders')),
 ('It also offers the cheaper setting as a quick fix. One click changes the line.',T('action',None,None,'Quick fix')),
 ('It is a standard language server, so it is not tied to one editor. An extension for Visual Studio Code is in the repository. It is new, and we want to hear how it works for you.',B('forebill lsp','a standard language server'))],'The price, next to the code.'),
('formats','One program for many formats','Not every team writes Terraform. Forebill reads more than that.',[
 ('This is a CloudFormation template. The bill looks the same as for any other project.',T('cf',COST)),
 ('This is Terragrunt, with a module and a value from another file.',T('terragrunt',COST)),
 ('And these are Kubernetes files. Here the cost is the share of a machine that each application needs.',T('kube',COST)),
 ('It also reads OpenTofu, plan and state files, the output of CDK and Pulumi, and Azure templates.',B('Terraform · OpenTofu · Terragrunt','CloudFormation · CDK · SAM','ARM · Pulumi · Kubernetes'))],'Bring the code that you have.'),
('clouds','AWS, Azure and Google Cloud','Three clouds, three price lists, and one way to read them.',[
 ('This project is on Azure. Two web servers, a database, and a Kubernetes cluster.',T('azure',COST)),
 ('It gets the same checks. Switching the database off at night and on weekends would save 199 dollars a month.',T('azure',r'^(Ways|    \$(198|172|142|135))',r'198')),
 ('This one is on Google Cloud. If the cluster grows to its limit, the bill goes from 441 dollars to more than 1,500.',T('google',COST,r'^Total')),
 ('AWS has the most, with 92 resource types. Azure has 35. Google Cloud is still basic, with 11.',B('AWS  92','Azure  35','Google Cloud  11'))],'One bill format for every cloud.'),
('gaps','What it does not know','An estimate that hides what it does not know is worse than no estimate.',[
 ('This project has three parts. The total includes only one of them.',T('gap',r'^(Monthly|aws|Total|Not|  aws_msk|  aws_db)',r'^Total')),
 ('Forebill says so, right under the total. One type has no price yet.',T('gap',r'^(Monthly|aws|Total|Not|  aws_msk|  aws_db)',r'^(Not|  aws_msk)')),
 ('And the size of the database was never set. It does not guess one.',T('gap',r'^(Monthly|aws|Total|Not|  aws_msk|  aws_db)',r'^  aws_db')),
 ('Forebill has prices for 141 resource types. Other tools have more. But you always see what is missing.',B('141 types with a price','The rest is listed'))],'Nothing is left out in silence.'),
('prices','Prices on your own computer','Where do the prices come from? From the public lists of the cloud providers.',[
 ('They come with the program. This shows each region, and the date of its prices.',T('doctor',r'^  (AWS|Azure|Google)')),
 ('Search for a machine, and you see every price for it, with the product code.',T('find',r'^(cache|ec2|rds|opensearch)',r'^ec2')),
 ('You can fetch fresh prices, or another region, with one command. You do not need a cloud account for that.',B('forebill prices update','eu-west-3')),
 ('The estimate itself needs no internet connection. It works on a train.',B('No account','No connection'))],'Your code never has to leave.'),
('reports','A report for everyone','The engineer wants a table. The manager wants a page. The pipeline wants a file.',[
 ('This is the web page. One file that anyone can open.',I('report',(0,0,1),'forebill estimate shop --format html')),
 ('The same estimate in euros. The rates come from the European Central Bank.',T('eur',COST,r'^Total')),
 ('And this is a table for a spreadsheet.',T('csv',(0,9),None,None,100)),
 ('There are also formats for build servers, code scanners and Slack.',B('text · md · json · html','csv · junit · sarif · slack'))],'One estimate, for every reader.'),
('web','Try it in the browser','You can try Forebill now, without installing anything.',[
 ('Open the page, and there is an example. The code is on the left, and the bill is on the right.',I('web1',(0,0,1),'srdjan-ethernal.github.io/forebill/estimate')),
 ('Paste your own code, and the bill changes.',I('web2',(0,0,1),'srdjan-ethernal.github.io/forebill/estimate')),
 ('The program runs inside the browser. Your code is not uploaded.',B('It runs in your browser','Nothing is uploaded')),
],'Try it with your own code.'),
]
EXTRA={
'hclbudget':['budget {','  monthly  = 2500','  increase = 500','}'],
'hclteam':['budget "search team" {','  tag     = "Team=search"','  monthly = 400','  level   = "warn"','}'],
'hclrule':['deny "no-gpu" {','  type      = "aws_launch_template"','  attribute = "instance_type"','  matches   = "^(p|g)[0-9]"','  message   = "GPU machines need approval from the platform team."','}'],
'hclmore':['tags {','  required = ["Owner"]','}','','check "gp3" { level = "block" }','','ignore "aws_instance.legacy" {','  rule   = "arm"','  reason = "No ARM build of this program"','  until  = "2027-06-30"','}','','allowed_regions = ["eu-central-1"]'],
'hclusage':['usage "aws_nat_gateway.main" {','  data_gb = [200, 400, 900]','}','','usage "aws_lb.web" {','  egress_gb = 640','}'],
}
END='srdjan-ethernal.github.io/forebill'
def lines(f):
    "Every spoken line of a film: (key, text, view)"
    return [('0',f[2],None)]+[(str(i+1),s[0],s[1]) for i,s in enumerate(f[3])]+[('z','Forebill. '+f[4],None)]
